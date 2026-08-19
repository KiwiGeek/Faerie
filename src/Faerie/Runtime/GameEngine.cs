using Faerie.Model;
using Faerie.Parsing;
using Faerie.Presentation;
using Faerie.Verbs;
using static Faerie.Verbs.VerbText;

namespace Faerie.Runtime;

/// <summary>
/// Drives a <see cref="Game"/>: prints the intro, describes rooms, parses each line the player
/// types, dispatches verbs (with reaction hooks), runs daemons, and keeps the title/status bars up
/// to date. The engine is UI-agnostic — it writes through an <see cref="ITerminal"/> and is fed
/// input by whatever host is driving it (the Avalonia fake terminal, a console, or a test).
/// </summary>
public sealed class GameEngine
{
    // Verbs that still work when the room is dark.
    private static readonly HashSet<string> DarkSafe =
    [
        StandardVerbIds.Go, StandardVerbIds.Inventory, StandardVerbIds.Wait, StandardVerbIds.Drop,
        StandardVerbIds.PushButton, StandardVerbIds.SwitchOff,
        StandardVerbIds.Help, StandardVerbIds.Quit, StandardVerbIds.Save, StandardVerbIds.Restore, StandardVerbIds.Score
    ];

    // Verbs still accepted after the game has ended (so the player can recover or leave).
    private static readonly HashSet<string> EndSafe =
    [
        StandardVerbIds.Help, StandardVerbIds.Score, StandardVerbIds.Restore, StandardVerbIds.Quit
    ];

    // Meta verbs that read or persist state without advancing the world a turn.
    private static readonly HashSet<string> NoTurn =
    [
        StandardVerbIds.Help, StandardVerbIds.Score, StandardVerbIds.Save,
        StandardVerbIds.Restore, StandardVerbIds.Quit
    ];

    private readonly Game _game;
    private readonly GameContext _context;
    private readonly List<ScheduledTimer> _timers;
    private readonly List<string> _undoSnapshots = [];
    private string? _lastSuccessfulCommand;
    private string? _lastRoomArtSpec;

    private const int MaxUndoDepth = 50;

    public GameEngine(Game game, ITerminal terminal, int? randomSeed = null)
    {
        _game = game;
        State = new GameState(game.World);
        _timers = [.. game.Timers];
        Out = new OutputWriter(terminal) { BaseStyle = terminal.DefaultStyle };
        Parser = new Parser(game.Verbs);
        Random = randomSeed is { } s ? new Random(s) : new Random();
        _context = new GameContext(this, State, Out);

        if (game.OutputFilters.Count > 0)
            Out.Transform = markup =>
            {
                string? text = markup;
                foreach (Func<GameContext, string, string?> filter in game.OutputFilters)
                {
                    if (text is null) break;          // an earlier filter suppressed it
                    text = filter(_context, text);
                }
                return text;
            };

        terminal.ConfigureBars(game.TitleBar is not null, game.StatusBar is not null);
    }

    public GameState State { get; }
    public GameContext Context => _context;
    public Game Game => _game;
    public OutputWriter Out { get; }
    public Parser Parser { get; }
    public Random Random { get; }
    public ITerminal Terminal => Out.Terminal;
    public int MaxScore => _game.MaxScore;

    /// <summary>Optional input prompt for the host (Sierra-style games).</summary>
    public string? InputPrompt => _game.InputPrompt;

    /// <summary>True once the player has quit or the game has ended.</summary>
    public bool IsFinished => State.IsOver || QuitRequested;
    public bool QuitRequested { get; private set; }

    // Hooks the host wires up for platform-specific behaviour (file dialogs, window close, ...).
    public Action? OnQuit { get; set; }

    /// <summary>Named save slots under a directory. Preferred over legacy <see cref="SaveProvider"/> hooks.</summary>
    public SaveSlotCatalog? SaveCatalog { get; set; }

    /// <summary>When <see cref="RequestSave"/> / <see cref="RequestRestore"/> have no slot label, the host may show a picker.</summary>
    public Func<SaveSlotPickRequest, string?>? PickSaveSlot { get; set; }

    /// <summary>Mid-turn prompts during verb execution (<see cref="GameContext.PromptLine"/>).</summary>
    public IPlayerInput? PlayerInput { get; set; }

    /// <summary>
    /// Optional host hook that waits while pumping the UI message loop so mid-turn output
    /// (e.g. <see cref="OutputWriter.OverwriteLine"/>) can paint. Falls back to
    /// <see cref="Thread.Sleep(int)"/> when unset.
    /// </summary>
    public Action<int>? PresentationDelay { get; set; }

    /// <summary>
    /// Optional host hook fired whenever location art is resolved (including <see langword="null"/>
    /// for a dark room or a room with no picture). The picture itself is written into the transcript
    /// via <see cref="ITerminal.WriteImage"/>; this hook is for tests and hosts that want a side channel.
    /// </summary>
    public Action<RoomArt?>? ShowRoomArt { get; set; }

    internal IPlayerInput RequirePlayerInput() =>
        PlayerInput ?? throw new InvalidOperationException(
            "Mid-turn input requires IPlayerInput. Wire PlayerInput on the host or use an in-memory provider in tests.");

    public Func<string>? SaveProvider { get; set; }      // legacy: returns a path to save to
    public Func<string?>? RestoreProvider { get; set; }  // legacy: returns a path to restore from, or null to cancel
    public Action<string>? WriteSave { get; set; }       // legacy: persist json to the given path
    public Func<string, string?>? ReadSave { get; set; } // legacy: read json from the given path

    // ---- lifecycle ------------------------------------------------------------------------

    /// <summary>Prints the intro and the opening room, runs the start hook, and paints the bars.</summary>
    public void Start()
    {
        Out.Clear();
        if (_game.Intro is { } intro)
        {
            Out.PrintLine(intro);
            Out.Blank();
        }

        EnterRoom(State.CurrentRoom, firstDescription: true);
        _game.OnStart?.Invoke(_context);
        _undoSnapshots.Clear();
        _lastSuccessfulCommand = null;
        RefreshBars();
        RefreshRoomDisplayIfEnabled();
    }

    /// <summary>When the last line failed to parse, a single corrected command the player can accept with Enter.</summary>
    public string? SuggestedInput { get; private set; }

    /// <summary>
    /// Processes a line that may contain several commands separated by <c>.</c> or <c>,</c>
    /// when the comma begins a new verb. Each sub-command runs through <see cref="Submit"/>.
    /// </summary>
    public void SubmitLine(string input)
    {
        if (QuitRequested) return;

        string trimmed = input.Trim();
        if (IsAgain(trimmed))
        {
            RepeatLastCommand();
            return;
        }

        if (IsUndo(trimmed))
        {
            UndoLastTurn();
            return;
        }

        IReadOnlyList<string> parts = CommandLine.SplitCommands(input, _game.Verbs);
        if (parts.Count <= 1)
        {
            Submit(parts.Count == 1 ? parts[0] : input);
            return;
        }

        _context.StopCommandChain = false;
        foreach (string part in parts)
        {
            Submit(part);
            if (QuitRequested || State.IsOver || _context.StopCommandChain) break;
        }
    }

    /// <summary>Processes one line of player input, advancing the world a turn if a command runs.</summary>
    public void Submit(string input)
    {
        if (QuitRequested) return;
        bool wasOver = State.IsOver;
        SuggestedInput = null;

        string trimmed = input.Trim();
        if (IsAgain(trimmed))
        {
            RepeatLastCommand();
            return;
        }

        if (IsUndo(trimmed))
        {
            UndoLastTurn();
            return;
        }

        if (TryApplyInputFilters(trimmed))
        {
            RefreshBars();
            return;
        }

        ParsedCommand command = Parser.Parse(input, new Scope(State, _context), State);

        switch (command.Status)
        {
            case ParseStatus.Empty:
                Out.PrintLine("I beg your pardon?");
                RefreshBars();
                return;
            case ParseStatus.UnknownVerb:
            case ParseStatus.UnknownObject:
            case ParseStatus.Ambiguous:
                SuggestedInput = command.SuggestedInput;
                Out.PrintLine(command.Message ?? "That doesn't make sense.");
                RefreshBars();
                return;
        }

        Verb verb = command.Verb!;

        // Once the game has ended, only meta verbs (restore/quit/help/score) are accepted.
        if (wasOver)
        {
            if (!EndSafe.Contains(verb.Id))
            {
                Out.PrintLine("The game is over. Type RESTORE to load a saved game, or QUIT.");
                RefreshBars();
                return;
            }

            RunCommands(verb, command, input, recordForAgain: false);
            RefreshBars();
            return;
        }

        // Darkness gate.
        if (!new Scope(State, _context).IsCurrentRoomLit && !DarkSafe.Contains(verb.Id))
        {
            Out.PrintLine("It's pitch black down here. You can't see a thing.");
            RefreshBars();
            return;
        }

        if (NoTurn.Contains(verb.Id) || !verb.TakesTurn)
        {
            RunCommands(verb, command, input, recordForAgain: false);
            RefreshBars();
            return;
        }

        ExecuteTurn(verb, command, input);
    }

    private void ExecuteTurn(Verb verb, ParsedCommand command, string input)
    {
        bool wasOver = State.IsOver;
        PushUndoSnapshot();
        RunCommands(verb, command, input, recordForAgain: true);

        // A turn has passed.
        State.TurnCount++;
        if (!IsFinished)
        {
            State.CurrentRoom.OnTurn?.Invoke(_context);
            foreach (TurnDaemon daemon in _game.Daemons)
            {
                if (IsFinished) break;
                daemon.Tick(_context);
            }

            TickTimers();
        }

        RefreshBars();

        if (!IsFinished)
        {
            PrintRoomArt(force: false);
            RefreshRoomDisplayIfEnabled();
        }

        // Announce the ending only on the turn it actually happens.
        if (State.IsOver && !wasOver)
            AnnounceEnding();
    }

    private void RepeatLastCommand()
    {
        if (_lastSuccessfulCommand is null)
        {
            Out.PrintLine("You haven't done anything yet!");
            RefreshBars();
            return;
        }

        Submit(_lastSuccessfulCommand);
    }

    private bool TryApplyInputFilters(string input)
    {
        foreach (Func<GameContext, string, InputFilterResult> filter in _game.InputFilters)
        {
            InputFilterResult result = filter(_context, input);
            if (result.ShouldContinue) continue;
            if (result.Message is not null)
                Out.PrintLine(result.Message);
            return true;
        }

        return false;
    }

    private void UndoLastTurn()
    {
        if (_undoSnapshots.Count == 0)
        {
            Out.PrintLine("Nothing to undo.");
            RefreshBars();
            return;
        }

        string snap = _undoSnapshots[^1];
        _undoSnapshots.RemoveAt(_undoSnapshots.Count - 1);
        RestoreSnapshot(snap);
        Out.PrintLine("[Previous turn undone.]");
        _lastRoomArtSpec = null;
        RefreshBars();
    }

    private void PushUndoSnapshot()
    {
        _undoSnapshots.Add(CreateSnapshot());
        if (_undoSnapshots.Count > MaxUndoDepth)
            _undoSnapshots.RemoveAt(0);
    }

    private static bool IsAgain(string trimmed) =>
        trimmed.Equals("again", StringComparison.OrdinalIgnoreCase) ||
        trimmed.Equals("g", StringComparison.OrdinalIgnoreCase);

    private static bool IsUndo(string trimmed) =>
        trimmed.Equals("undo", StringComparison.OrdinalIgnoreCase);

    private void RunCommands(Verb verb, ParsedCommand command, string input, bool recordForAgain)
    {
        IReadOnlyList<Thing> targets = command.DirectObjects.Count > 0
            ? command.DirectObjects
            : command.DirectObject is { } single ? [single] : [];

        if (targets.Count == 0)
        {
            RunCommand(verb, command, input);
            if (recordForAgain)
                _lastSuccessfulCommand = input;
            return;
        }

        foreach (Thing target in targets)
        {
            ParsedCommand step = new()
            {
                Status = command.Status,
                Verb = command.Verb,
                Direction = command.Direction,
                DirectObject = target,
                DirectObjects = command.DirectObjects,
                IsAll = command.IsAll,
                IndirectObject = command.IndirectObject,
                Preposition = command.Preposition,
                DirectObjectText = command.DirectObjectText,
                IndirectObjectText = command.IndirectObjectText
            };
            RunCommand(verb, step, input);
            if (QuitRequested || State.IsOver) break;
        }

        if (recordForAgain)
            _lastSuccessfulCommand = input;
    }

    private void RunCommand(Verb verb, ParsedCommand command, string input)
    {
        VerbContext vctx = new(this, State, Out)
        {
            Verb = verb,
            RawInput = input,
            DirectObject = command.DirectObject,
            IndirectObject = command.IndirectObject,
            Preposition = command.Preposition,
            Direction = command.Direction,
            DirectObjectText = command.DirectObjectText,
            IndirectObjectText = command.IndirectObjectText
        };

        // before-reactions can fully handle (and override) the verb
        if (_game.Reactions.RunBefore(vctx) != VerbResult.Done)
            verb.Handler(vctx);

        _game.Reactions.RunAfter(vctx);
    }

    // ---- movement & description -----------------------------------------------------------

    public void MovePlayerTo(Room room)
    {
        State.CurrentRoom = room;
        bool first = !room.Has(Attr.Visited);
        EnterRoom(room, firstDescription: first);
    }

    private void EnterRoom(Room room, bool firstDescription)
    {
        room.OnEnter?.Invoke(_context);
        if (!room.Has(Attr.Visited))
        {
            room.OnFirstEnter?.Invoke(_context);
            room.Set(Attr.Visited);
        }

        if (!IsFinished)
            PresentRoom(firstDescription ? RoomDescribeMoment.FirstEnter : RoomDescribeMoment.ReEnter);
    }

    /// <summary>Describes the current room for the given moment (enter, look, lighting, …).</summary>
    public void PresentRoom(RoomDescribeMoment moment)
    {
        if (_game.RoomPresentation?.DescribeRoom is { } custom)
        {
            custom(new RoomDescribeContext(_context, State.CurrentRoom, moment));
            return;
        }

        PresentRoomInfocom(moment);
    }

    /// <summary>
    /// Writes the current room's illustration into the transcript. When <paramref name="force"/> is
    /// false, a picture is only reprinted if the resolved spec changed (so WAIT does not spam).
    /// </summary>
    public void PrintRoomArt(bool force = false)
    {
        Room room = State.CurrentRoom;
        RoomArt? art = new Scope(State, _context).IsLit(room) ? room.ResolveArt(_context) : null;
        ShowRoomArt?.Invoke(art);

        string? spec = art?.DisplaySpec;
        if (string.IsNullOrEmpty(spec))
        {
            _lastRoomArtSpec = null;
            return;
        }

        if (!force && spec == _lastRoomArtSpec)
            return;

        _lastRoomArtSpec = spec;
        Out.PrintImage(spec);
    }

    /// <summary>Prints the current room's heading, description, contents and exits.</summary>
    public void DescribeCurrentRoom(bool verbose) =>
        PresentRoom(verbose ? RoomDescribeMoment.Look : RoomDescribeMoment.ReEnter);

    private void PresentRoomInfocom(RoomDescribeMoment moment)
    {
        Room room = State.CurrentRoom;
        Scope scope = new(State, _context);

        Out.Blank();
        Out.PrintLine($"{{bold}}{{fg:white}}{room.Name}{{/}}{{/}}");
        PrintRoomArt(force: true);

        if (!scope.IsLit(room))
        {
            Out.PrintLine("It is pitch dark, and you can see nothing.");
            return;
        }

        bool fullDescription = moment is RoomDescribeMoment.FirstEnter
            or RoomDescribeMoment.Look
            or RoomDescribeMoment.LightingChanged;

        Out.PrintLine(fullDescription ? room.ResolveDescription(_context) : room.ResolveBrief(_context));

        DescribeContents(room);
        DescribeExits(room);
    }

    /// <summary>Legacy name for <see cref="RefreshRoomDisplay"/>.</summary>
    public void PrintRoomBanner() => RefreshRoomDisplay();

    /// <summary>Runs the configured per-turn room refresh hook, if any.</summary>
    public void RefreshRoomDisplay()
    {
        _game.RoomPresentation?.RefreshRoomDisplay?.Invoke(_context);
    }

    private void RefreshRoomDisplayIfEnabled()
    {
        if (_game.RoomPresentation?.RefreshRoomDisplay is not null)
            RefreshRoomDisplay();
    }

    // ---- describe helpers (Infocom default) -----------------------------------------------

    private void DescribeContents(Room room)
    {
        List<Thing> loose = State.ContentsOf(room)
            .Where(t => !t.Has(Attr.Concealed) && !t.Has(Attr.Scenery) && !t.Has(Attr.Animate))
            .ToList();

        List<Thing> creatures = State.ContentsOf(room)
            .Where(t => !t.Has(Attr.Concealed) && t.Has(Attr.Animate))
            .ToList();

        List<Thing> plain = [];
        foreach (Thing thing in loose)
        {
            // A custom initial line is shown only while the thing sits in its original spot.
            if (thing.InitialDescription is { } line &&
                State.PlacementOf(thing) == thing.InitialPlacement)
                Out.PrintLine(line);
            else
                plain.Add(thing);
        }

        if (plain.Count > 0)
        {
            string list = JoinWithAnd(plain.Select(A));
            Out.PrintLine($"You can see {list} here.");
        }

        foreach (Thing creature in creatures)
            Out.PrintLine(creature.InitialDescription ?? $"{Cap(A(creature))} is here.");
    }

    private void DescribeExits(Room room)
    {
        if (room.Exits.Count == 0) return;
        string exits = JoinWithAnd(room.Exits.Keys.Select(d => d.ToDisplayString()));
        Out.PrintLine($"{{fg:darkgray}}Exits: {exits}.{{/}}");
    }

    // ---- scheduled timers -----------------------------------------------------------------

    internal void ScheduleIn(string? name, int turns, Action<GameContext> action, Func<GameContext, bool>? when = null)
    {
        if (name is not null)
            CancelSchedule(name);

        _timers.Add(new ScheduledTimer
        {
            Name = name,
            DueAtTurn = State.TurnCount + turns + 1,
            Action = action,
            Condition = when
        });
    }

    internal void CancelSchedule(string name)
    {
        foreach (ScheduledTimer timer in _timers)
        {
            if (timer.Name == name)
                timer.Cancelled = true;
        }
    }

    private void TickTimers()
    {
        foreach (ScheduledTimer timer in _timers)
        {
            if (IsFinished) break;
            timer.Tick(_context);
        }
    }

    // ---- meta-verb plumbing ---------------------------------------------------------------

    public void ShowHelp()
    {
        Out.PrintLine("{bold}How to play{/}");
        Out.PrintLine("Type short commands such as LOOK, EXAMINE LANTERN, TAKE KEY, GO NORTH (or just N),");
        Out.PrintLine("OPEN DOOR, PUT COIN IN SLOT, GIVE BONE TO DOG, INVENTORY (I), WAIT (Z).");
        Out.PrintLine("Movement: N S E W NE NW SE SW UP DOWN IN OUT.");
        Out.PrintLine("Other commands: SAVE, RESTORE, SCORE, QUIT, AGAIN (G), UNDO. Press F11 to toggle fullscreen.");
    }

    public void RequestQuit()
    {
        Out.PrintLine("Until next time...");
        RequestClose();
    }

    /// <summary>Stops the host without farewell text (e.g. the player closed the window).</summary>
    public void RequestClose()
    {
        if (QuitRequested) return;
        QuitRequested = true;
        OnQuit?.Invoke();
    }

    public void RequestSave(string? slotLabel = null) =>
        PersistSlot(slotLabel, isRestore: false);

    public void RequestRestore(string? slotLabel = null) =>
        PersistSlot(slotLabel, isRestore: true);

    private void PersistSlot(string? slotLabel, bool isRestore)
    {
        if (SaveCatalog is { } catalog)
        {
            string? label = ResolveSlotLabel(catalog, slotLabel, isRestore);
            if (label is null)
            {
                Out.PrintLine(isRestore ? "Restore cancelled." : "Save cancelled.");
                return;
            }

            if (isRestore)
                RestoreFromCatalog(catalog, label);
            else
                SaveToCatalog(catalog, label);
            return;
        }

        if (isRestore)
            RequestRestoreLegacy();
        else
            RequestSaveLegacy();
    }

    private string? ResolveSlotLabel(SaveSlotCatalog catalog, string? slotLabel, bool isRestore)
    {
        if (!string.IsNullOrWhiteSpace(slotLabel))
            return catalog.NormalizeLabel(slotLabel);

        if (PickSaveSlot is { } pick)
        {
            var slots = catalog.ListSlots();
            if (isRestore && slots.Count == 0)
            {
                Out.PrintLine("No save files found.");
                return null;
            }

            return pick(new SaveSlotPickRequest(
                isRestore ? SavePickMode.Restore : SavePickMode.Save,
                slots));
        }

        return "";
    }

    private void SaveToCatalog(SaveSlotCatalog catalog, string? label)
    {
        try
        {
            catalog.Write(label, SaveSystem.Capture(State, _game.Daemons, _timers));
            Out.PrintLine($"{catalog.DisplayName(label)} saved.");
        }
        catch (Exception ex)
        {
            Out.PrintLine($"{{fg:lightred}}Save failed: {ex.Message}{{/}}");
        }
    }

    private void RestoreFromCatalog(SaveSlotCatalog catalog, string? label)
    {
        try
        {
            if (catalog.Read(label) is not { } json)
            {
                Out.PrintLine($"{catalog.DisplayName(label)} never saved.");
                return;
            }

            SaveSystem.Restore(json, State, _game.Daemons, _timers);
            _undoSnapshots.Clear();
            Out.PrintLine($"Restoring from {catalog.DisplayName(label)}");
            Out.Blank();
            DescribeCurrentRoom(verbose: true);
        }
        catch (Exception ex)
        {
            Out.PrintLine($"{{fg:lightred}}Restore failed: {ex.Message}{{/}}");
        }
    }

    private void RequestSaveLegacy()
    {
        if (SaveProvider is null || WriteSave is null)
        {
            Out.PrintLine("Saving isn't available in this build.");
            return;
        }

        try
        {
            string slot = SaveProvider();
            WriteSave(SaveSystem.Capture(State, _game.Daemons, _timers));
            Out.PrintLine("Game saved.");
            _ = slot;
        }
        catch (Exception ex)
        {
            Out.PrintLine($"{{fg:lightred}}Save failed: {ex.Message}{{/}}");
        }
    }

    private void RequestRestoreLegacy()
    {
        if (RestoreProvider is null || ReadSave is null)
        {
            Out.PrintLine("Restoring isn't available in this build.");
            return;
        }

        try
        {
            if (RestoreProvider() is not { } slot) { Out.PrintLine("Restore cancelled."); return; }
            if (ReadSave(slot) is not { } json) { Out.PrintLine("No save found."); return; }

            SaveSystem.Restore(json, State, _game.Daemons, _timers);
            _undoSnapshots.Clear();
            Out.PrintLine("Game restored.");
            DescribeCurrentRoom(verbose: true);
        }
        catch (Exception ex)
        {
            Out.PrintLine($"{{fg:lightred}}Restore failed: {ex.Message}{{/}}");
        }
    }

    /// <summary>Captures the current game to a JSON string (for hosts that manage their own files).</summary>
    public string CreateSnapshot() => SaveSystem.Capture(State, _game.Daemons, _timers);

    /// <summary>Restores game state from a JSON snapshot and clears the undo stack.</summary>
    public void LoadSnapshot(string json)
    {
        RestoreSnapshot(json);
        _undoSnapshots.Clear();
    }

    private void RestoreSnapshot(string json) => SaveSystem.Restore(json, State, _game.Daemons, _timers);

    private void AnnounceEnding()
    {
        Out.Blank();
        Out.PrintLine(State.PlayerWon
            ? "{bold}{fg:lightgreen}*** You have won ***{/}{/}"
            : "{bold}{fg:lightred}*** Game over ***{/}{/}");
        if (MaxScore > 0)
            Out.PrintLine($"Final score: {State.Score}/{MaxScore} in {State.TurnCount} turns.");
        Out.PrintLine("Type RESTORE to load a saved game, or QUIT.");
    }

    // ---- bars -----------------------------------------------------------------------------

    /// <summary>Recomputes the title/status bars for the current terminal width. Call after a resize.</summary>
    public void RefreshStatusBars() => RefreshBars();

    private void RefreshBars()
    {
        if (!Terminal.SupportsBars) return;

        if (_game.TitleBar is { } title)
            Terminal.SetTitleBar(BarComposer.Compose(
                title(_context), Terminal.Columns, Terminal.TitleBarInsetLeft, Terminal.TitleBarInsetRight));

        if (_game.StatusBar is { } status)
            Terminal.SetStatusBar(BarComposer.Compose(status(_context), Terminal.Columns));
    }

    // ---- helpers --------------------------------------------------------------------------

    private static string JoinWithAnd(IEnumerable<string> items)
    {
        List<string> list = items.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            2 => $"{list[0]} and {list[1]}",
            _ => string.Join(", ", list.Take(list.Count - 1)) + $", and {list[^1]}"
        };
    }
}
