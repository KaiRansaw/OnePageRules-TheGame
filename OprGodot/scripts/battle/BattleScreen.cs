using FDG;
using FdgRaylib.Game;
using FdgRaylib.Rendering;
using Godot;
using OprGodot.Hud;
using OprGodot.Forge;

namespace OprGodot.Battle;

/// <summary>
/// A game in progress (port steps 3-4): the 3D table and the HUD Kai decided on 2026-11-10 (port plan step 1b,
/// <c>mockups/MockFinal.tscn</c>). Round box top-left with the army list under it, the selected unit's card and
/// the 2x2 actions bottom-left, the prompt line top-centre, Top view / Report / Armies / Menu top-right, the
/// Mission panel over the battle report bottom-right, enemy info as a hover tooltip that a click pins.
///
/// <para>Decisions the Godot build has a screen for go to the player; the rest are made by the official bot
/// for the player (autopilot, <see cref="HybridResolverRegistry"/>) and the prompt line says so.</para>
/// </summary>
public partial class BattleScreen : Control, IOwnBackdrop, OprGodot.Hud.ILooked, Screens.ISettingsAware, Pads.IPadCamera, Pads.IPadWheel, Pads.IPadAutoPlace, Pads.IPadTargets, Pads.IPadSeats, Pads.IPadKeys, Pads.IPadPanels
{
    public GameSession Session { get; set; } = null!;

    /// <summary>How to Play's practice battle (2026-11-24): set by its start screen, with the lesson to continue from; null otherwise.</summary>
    public int? HowToPlayFrom { get; set; }
    private HowTo.HowToPlayCoach? _coach;
    public OprGodot.Hud.Looks.ELook Look => OprGodot.Hud.Looks.For(Session.Lobby.Vm.GameSystem);

    private BattleTable _table = null!;
    private Control _hud = null!;

    // HUD parts refreshed each tick.
    private Label _round = null!, _roundOf = null!, _turn = null!, _turnLine = null!, _prompt = null!, _promptHint = null!;
    private HBoxContainer _objectiveCounts = null!;
    private Label? _objectiveHead;
    private VBoxContainer _armyRows = null!, _reportRows = null!, _missionBody = null!;
    private Label _armyHead = null!;
    private PanelContainer _unitBlock = null!, _actionBlock = null!;
    private VBoxContainer _unitCard = null!;
    private CollapsePanel _mission = null!;
    private Control? _gameOver;

    // Decisions waiting on the player, from the Godot resolvers (BattleDecisions).
    public BattleDecisions Decisions { get; private set; } = null!;

    // Camera: orbit around a point on the table.
    private Vector3 _focus;
    private float _yaw, _pitch = 52f, _distance = 64f;
    private bool _topView;
    private float _savedPitch = 52f;
    private Vector2? _dragRotate, _dragPan;

    // Hover / pinning enemy info.
    private IUnit? _hoverUnit;
    private double _hoverTime;
    private Control? _hoverTip;
    private readonly Dictionary<UnitID, FloatingPanel> _pinned = new();

    private int _logVersion = -1;
    private double _tick;
    private string _armySig = "", _cardSig = "";

    public override void _Ready()
    {
        MenuBackdrop.Instance?.SetActive(false);
        BattleDecisions.PortraitFaction = u => Session.SeatOf(u.PlayerID)?.Faction ?? "";
        Session.Report.BeatSeen += OnBeat;
        // The table takes the clicks the HUD doesn't: this screen is the bottom-most control under the pointer
        // wherever no panel is, so table clicks arrive in _GuiInput. (In 1.45 they were left for
        // _UnhandledInput, and the main scene's full-window control ate them first - nothing on the table
        // could be clicked.)
        MouseFilter = MouseFilterEnum.Stop;

        _table = new BattleTable { Session = Session };
        AddChild(_table);
        _focus = Vector3.Zero;
        // The side trays (2026-11-26) are part of the view: frame the table with a tray at each end.
        float span = _table.W + 2 * (BattleTable.TrayW + BattleTable.TrayGap + 3f);
        _distance = (Mathf.Max(span, _table.D) * 0.95f + 10f) * Horizon.DistanceScale;
        // The army list and unit card cover the left of the screen: start looking a little left of the middle, so the
        // whole of your tray shows beside them.
        _focus = new Vector3(-span * 0.06f, 0, 0);
        // Kai, 2026-11-18 (camera "4"): on the battlefield the camera starts a little lower, looking across the field.
        if (Horizon.On) { _pitch = 42f; _savedPitch = 42f; }

        _hud = new Control { MouseFilter = MouseFilterEnum.Ignore, Name = "Hud" };
        _hud.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_hud);
        Decisions = new BattleDecisions(this);
        BuildHud();
        ApplyCamera();
        if (Session.Watching != null) BuildReplayBar();
        if (HowToPlayFrom is { } from && FdgRaylib.Tutorial.HowToPlayLauncher.Playing is { } taught)
        {
            _coach = new HowTo.HowToPlayCoach { Screen = this, System = taught, ContinueFrom = from, Name = "HowToPlayCoach" };
            _hud.AddChild(_coach);
        }
    }

    public override void _ExitTree()
    {
        Session.Report.BeatSeen -= OnBeat;
        MenuBackdrop.Instance?.SetActive(true);
        Session.Watching?.Dispose();
    }

    // Attacks arrive on the engine thread; the table effect is played on the next frame.
    private readonly System.Collections.Concurrent.ConcurrentQueue<FDG.Presentation.Beats.AttackBeat> _shots = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<FDG.Presentation.Beats.CriticalHitBeat> _crits = new();
    private readonly System.Collections.Concurrent.ConcurrentQueue<FDG.ModelID> _flinches = new();
    private void OnBeat(FDG.Presentation.PresentationBeat beat)
    {
        if (beat is FDG.Presentation.Beats.AttackBeat a && _shots.Count < 64) _shots.Enqueue(a);
        if (beat is FDG.Presentation.Beats.CriticalHitBeat c && _crits.Count < 16) _crits.Enqueue(c);
        if (beat is FDG.Presentation.Beats.ModelWoundedBeat wb && _flinches.Count < 128) _flinches.Enqueue(wb.Model);
    }

    private VBoxContainer? _critStack;

    /// <summary>
    /// Critical Hits (Kai, 2026-11-23, mockup 1): the roll shown with its whole table, the result picked out, beside
    /// the battle report. Stays a few seconds; the same table is in the attack's report block afterwards.
    /// </summary>
    private void ShowCritical(FDG.Presentation.Beats.CriticalHitBeat c)
    {
        if (_critStack == null || !IsInstanceValid(_critStack))
        {
            _critStack = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, GrowVertical = GrowDirection.Begin, GrowHorizontal = GrowDirection.Begin };
            _critStack.AddThemeConstantOverride("separation", 6);
            HudKit.Place(_hud, _critStack, LayoutPreset.BottomRight, new Vector2(-Pad - 390, -Pad));
        }
        var v = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0), MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 4);
        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        head.AddChild(HudKit.Text($"CRITICAL HIT - {c.TableName.ToUpperInvariant()}", 18, HudKit.Lime, HudKit.Exo(800)));
        head.AddChild(HudKit.Grow());
        head.AddChild(HudKit.Text($"{c.AttackerName} -> {c.TargetName}", 13, HudKit.Dim, HudKit.Semi));
        v.AddChild(head);
        v.AddChild(Wrapped($"{c.WeaponName} rolled a 6 to hit - one critical per fight. The die: {c.Die}", 14, HudKit.Dim, HudKit.Medium));
        v.AddChild(CriticalTable(c));
        v.AddChild(Wrapped("Result: " + c.Result, 15, HudKit.Fg, HudKit.Semi));
        var panel = HudKit.Panel(Tight(10), v);
        panel.MouseFilter = MouseFilterEnum.Ignore;
        _critStack.AddChild(panel);
        while (_critStack.GetChildCount() > 3) _critStack.GetChild(0).QueueFree();
        GetTree().CreateTimer(7.0).Timeout += () => { if (IsInstanceValid(panel)) panel.QueueFree(); };
    }

    /// <summary>ScriptedRun "crit:Bladed|6": shows that table's roll panel over the battle (a UI check of the book's wording).</summary>
    public void ShowCriticalExample(FDG.CriticalHits.EType type, int die)
    {
        var sys = Session.Lobby.Vm.GameSystem;
        var rows = FDG.CriticalHits.Rows(type, sys).Select(r => new FDG.Presentation.Beats.CriticalRow(r.Range, r.Effect.Name, r.Effect.Text)).ToList();
        var e = FDG.CriticalHits.Roll(type, die, sys);
        ShowCritical(new FDG.Presentation.Beats.CriticalHitBeat(null, null, "Example", "Target", "Example Weapon",
            FDG.CriticalHits.TypeName(type), die, rows, die <= 3 ? 0 : die <= 5 ? 1 : 2, FDG.CriticalHits.Describe(e, "Target")));
    }

    /// <summary>A critical table's three rows, the one rolled picked out (also used in the report's block card).</summary>
    private static Control CriticalTable(FDG.Presentation.Beats.CriticalHitBeat c)
    {
        var grid = new GridContainer { Columns = 3, MouseFilter = MouseFilterEnum.Ignore };
        grid.AddThemeConstantOverride("h_separation", 10);
        grid.AddThemeConstantOverride("v_separation", 2);
        for (int i = 0; i < c.Rows.Count; i++)
        {
            bool picked = i == c.Picked;
            Color col = picked ? HudKit.Lime : HudKit.Dim;
            Font font = picked ? HudKit.Bold : HudKit.Medium;
            // The book's wording runs to several lines; the roll and its name sit level with the first one.
            var range = HudKit.Text((picked ? "> " : "  ") + c.Rows[i].Range, 14, col, HudKit.Bold);
            range.VerticalAlignment = VerticalAlignment.Top;
            range.SizeFlagsVertical = SizeFlags.Fill;
            grid.AddChild(range);
            var name = HudKit.Text(c.Rows[i].Name, 14, picked ? HudKit.Lime : HudKit.Fg, font);
            name.VerticalAlignment = VerticalAlignment.Top;
            name.SizeFlagsVertical = SizeFlags.Fill;
            grid.AddChild(name);
            var text = HudKit.Text(c.Rows[i].Text, 13, picked ? HudKit.Fg : HudKit.Dim, font);
            text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            text.CustomMinimumSize = new Vector2(230, 0);
            grid.AddChild(text);
        }
        return grid;
    }

    public BattleTable Table => _table;

    /// <summary><c>--autoplay</c>: the test driver answers every decision (see <see cref="Decision.AutoPlay"/>).</summary>
    private static readonly bool AutoPlayRequested = OS.GetCmdlineUserArgs().Any(x => x.StartsWith("--autoplay"));

    /// <summary><c>--autoplay=ActivateDecision,MoveDecision</c> limits it to those kinds (a screenshot of the rest).</summary>
    private static readonly HashSet<string>? AutoPlayOnly = OS.GetCmdlineUserArgs().FirstOrDefault(x => x.StartsWith("--autoplay="))
        ?["--autoplay=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    /// <summary>Which kinds of decision the test driver has answered (printed once each, so a run's log shows what was exercised).</summary>
    private static readonly Dictionary<string, int> AutoPlayCounts = new();

/// <summary><c>--hold=WoundsDecision,...</c>: kinds the test driver leaves open until ScriptedRun's "snapall" has
    /// photographed one of each (the in-game UI catalogue).</summary>
    public static readonly HashSet<string> Hold = OS.GetCmdlineUserArgs().FirstOrDefault(x => x.StartsWith("--hold="))
        ?["--hold=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet() ?? new HashSet<string>();

    private static bool AutoPlays(Decision d) => !Hold.Contains(d.SnapName) && !Hold.Contains(d.GetType().Name) && (AutoPlayOnly == null || AutoPlayOnly.Contains(d.GetType().Name));
    public Control Hud => _hud;

    // ================================================================== frame

    public override void _Process(double delta)
    {
        long t0 = PerfProbe.Start(); UpdateHover(delta); PerfProbe.Stop("hover", t0);
        // Alt held over a report block: the card shows every die too (and back when it's let go).
        if (_cardBlock != null && _blockCard != null && IsInstanceValid(_blockCard) && Input.IsKeyPressed(Key.Alt) != _cardDice)
            ShowBlockCard(_cardBlock);
        while (_shots.TryDequeue(out var shot))
        {
            IUnit? attacker = shot.AttackerUnit is { } au ? Session.Table.Units.Objects.FirstOrDefault(u => u.ID.Equals(au)) : null;
            _table.Attack(shot.From, shot.To, shot.VolleyCount, shot.IsMelee, shot.WeaponName, shot.HitCount, shot.AttackCount,
                big: AttackLook.IsBig(attacker, shot.WeaponName, shot.IsMelee));
        }
        while (_flinches.TryDequeue(out var hurt)) _table.Flinch(hurt);
        while (_crits.TryDequeue(out var crit)) ShowCritical(crit);
        if (AutoPlayRequested && Decisions.Current is { } open && AutoPlays(open))
        {
            Decisions.Prompt();
            if (!open.Done) { if (AutoPlayCounts.TryAdd(open.GetType().Name, 0)) GD.Print($"Autoplay: first {open.GetType().Name}"); open.AutoPlay(this); }
        }
        if (Session.Watching != null) ReplayTick(delta);
        _tick += delta;
        if (_tick < 0.15) return;
        _tick = 0;
        t0 = PerfProbe.Start(); RefreshHud(); PerfProbe.Stop("hud(every 0.15s)", t0);
    }

    // ================================================================== camera

    /// <summary>Back from Settings (opened from the Esc menu): the table is set again under the new settings.</summary>
    public void SettingsChanged()
    {
        _table.Restage();
        ApplyCamera();
    }

    /// <summary>Test driver: put the camera at a pitch, distance and turn (screenshot checks).</summary>
    public void SetView(float pitch, float distance, float yaw) { _pitch = pitch; _distance = distance; _yaw = yaw; ApplyCamera(); }

    private void ApplyCamera()
    {
        float pitch = _topView ? 89.5f : _pitch;
        Vector3 offset = new Vector3(0, 0, _distance).Rotated(Vector3.Right, -Mathf.DegToRad(pitch)).Rotated(Vector3.Up, Mathf.DegToRad(_yaw));
        _table.Camera.Position = _focus + offset;
        _table.Camera.LookAt(_focus, _topView ? Vector3.Forward.Rotated(Vector3.Up, Mathf.DegToRad(_yaw)) : Vector3.Up);
        Horizon.FollowCamera(_table, _distance);
    }

    /// <summary>The terrain drawn by what it does (the Map Maker's Rules view).</summary>
    public void ToggleRulesView()
    {
        _table.RulesView = !_table.RulesView;
        Toast(_table.RulesView ? "Rules view: terrain coloured by its rules. V to go back." : "Rules view off.");
    }

    /// <summary>F / the Sight button: what the selected unit can see, per weapon range (<see cref="BattleTable.SightView"/>).</summary>
    public void ToggleSightView()
    {
        _table.SightView = !_table.SightView;
        Toast(_table.SightView
            ? (VolumetricSightOn ? "Sight view (Volumetric line of sight): " : "Sight view: ")
              + "coloured ground = the selected unit can shoot a normal-sized model there, in the colour of the weapon range that reaches. Dark = in reach but out of sight. F to turn off."
            : "Sight view off.");
    }

    private static bool VolumetricSightOn => FDG.Stages.VolumetricSight.On;

    public void ToggleTopView()
    {
        _topView = !_topView;
        if (_topView) { _savedPitch = _pitch; _distance = Mathf.Max(_distance, Mathf.Max((_table.W + 2 * (BattleTable.TrayW + BattleTable.TrayGap + 3f)) * 0.62f, _table.D * 1.2f) * Horizon.DistanceScale); }
        else _pitch = _savedPitch;
        ApplyCamera();
    }

    public void FocusOn(Vector3 point)
    {
        _focus = new Vector3(point.X, 0, point.Z);
        ApplyCamera();
    }

    // Tab is taken before the GUI sees it: otherwise it only moves keyboard focus between HUD buttons.
    public override void _Input(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Tab } && IsVisibleInTree())
        {
            SelectNextReady();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is not InputEventMouse) return;
        // Wheel and clicks only count when the pointer is on the table itself, not on a panel (whose events
        // bubble up here): scrolling a list or the report must not zoom the map (Kai, 2026-11-11). Releases and
        // drags already under way always go through, so a camera drag that ends over a panel still ends.
        bool onTable = GetViewport().GuiGetHoveredControl() == this;
        bool starts = e is InputEventMouseButton { Pressed: true };
        if (starts && !onTable) return;
        if (e is InputEventMouseMotion && _dragRotate == null && _dragPan == null && !_leftHeld && !_grabbing) return;
        TableMouse(e);
        AcceptEvent();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventMouse) return;
        // A controller's B (menu highlight mode) is "ui_cancel", which App reads as Back - that walked out of the battle
        // into the lobby (Kai, 2026-11-24). In a battle it does what Esc does: close the menu, step back, else open the menu.
        if (IsVisibleInTree() && e is InputEventJoypadButton && e.IsActionPressed("ui_cancel"))
        {
            if (_menu != null && IsInstanceValid(_menu)) CloseMenu();
            else if (_pinned.Count > 0) CloseNewestPin();
            // Kai, 2026-11-25: B only steps back - pressed again with nothing left to step back from it no longer opens the
            // menu (Start does), so pressing it repeatedly doesn't flip between the table and the menu.
            else Decisions.Cancel();
            GetViewport().SetInputAsHandled();
            return;
        }
        // A hidden screen still gets unhandled keys. With Settings open over the battle (Esc menu -> Settings) every
        // key meant for Settings was played on the table underneath: Esc stepped back out of the open decision or
        // opened the Esc menu again (and Settings stayed up), 1-9 pressed action buttons, Space confirmed a move.
        if (!IsVisibleInTree()) return;
        TableKeys(e);
    }

    private void TableMouse(InputEvent e)
    {
        switch (e)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _distance = Mathf.Max(8f * Horizon.DistanceScale, _distance * 0.9f); ApplyCamera(); break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _distance = Mathf.Min(220f * Horizon.DistanceScale, _distance * 1.1f); ApplyCamera(); break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Right } mb:
                _dragRotate = mb.Pressed ? mb.Position : null;
                // A right CLICK (not a drag to turn the camera): drop the placed move / shot, step back, drop the
                // picked unit (Kai, 2026-11-10) - and only then close the newest pinned enemy window.
                // Kai, 2026-11-14: a right click off the selected unit also lets go of it (its highlight goes).
                if (!mb.Pressed && mb.Position.DistanceTo(_rightDown) < 4 && !Decisions.RightClick())
                {
                    IModel? under = _table.ModelAt(mb.Position);
                    if (_selected != null && (under == null || !_selected.Models.Any(m => m.ID.Equals(under.ID))))
                        ClearSelection();
                    else if (_pinned.Count > 0) CloseNewestPin();
                }
                if (mb.Pressed) _rightDown = mb.Position;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Middle } mb:
                _dragPan = mb.Pressed ? mb.Position : null; break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } mb:
                // Kai, 2026-11-12: click places as before; holding the button and dragging then turns what was placed
                // towards the pointer (deployment and moves).
                // Kai, 2026-11-13: Shift + drag draws a box round your models (moves pick the models inside).
                if (mb.Pressed && mb.ShiftPressed && Decisions.WantsBox) { _boxFrom = mb.Position; ShowBox(mb.Position, mb.Position); break; }
                if (!mb.Pressed && _boxFrom is { } bf)
                {
                    _boxFrom = null;
                    _box?.Hide();
                    if (bf.DistanceTo(mb.Position) > 6f) Decisions.TableBox(bf, mb.Position);
                    else OnLeftClick(mb.Position);
                    break;
                }
                // Kai, 2026-11-17: press on one of the models being set up or moved and drag it where you want it.
                if (!mb.Pressed && _grabbing)
                {
                    _grabbing = false;
                    Decisions.TableDrop(mb.Position, _grabMoved);
                    break;
                }
                if (mb.Pressed && Decisions.TableGrab(mb.Position)) { _grabbing = true; _grabMoved = false; _leftDown = mb.Position; break; }
                if (mb.Pressed) { OnLeftClick(mb.Position); _leftDown = mb.Position; _leftHeld = true; _aiming = false; }
                else { _leftHeld = false; _aiming = false; }
                break;
            case InputEventMouseMotion mm when _grabbing:
                if (_grabMoved || mm.Position.DistanceTo(_leftDown) > 6f) { _grabMoved = true; Decisions.TableDrag(mm.Position); }
                break;
            case InputEventMouseMotion mm when _boxFrom is { } from:
                ShowBox(from, mm.Position);
                break;
            case InputEventMouseMotion mm when _leftHeld && (_aiming || mm.Position.DistanceTo(_leftDown) > 8f):
                _aiming = Decisions.TableAim(mm.Position);
                if (!_aiming) _leftHeld = false; // nothing to turn: an ordinary drag
                break;
            case InputEventMouseMotion mm when _dragRotate is { } r:
                _yaw -= (mm.Position.X - r.X) * 0.3f;
                // Settings -> Camera -> "Invert tilt" swaps which way a drag tilts (the switch was saved but nothing read it).
                if (!_topView) _pitch = Mathf.Clamp(_pitch + (mm.Position.Y - r.Y) * 0.25f * TiltDirection, 15f, 88f);
                _dragRotate = mm.Position;
                ApplyCamera();
                break;
            case InputEventMouseMotion mm when _dragPan is { } p:
                Pan((mm.Position - p) * -_distance / Horizon.DistanceScale * 0.0016f);
                _dragPan = mm.Position;
                break;
        }
    }

    /// <summary>A controller's battle button in menu-highlight mode (X = Space, Start = Esc...), as if the key was pressed.</summary>
    public void PadKey(Key key) => TableKeys(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true });

    private void TableKeys(InputEvent e)
    {
        switch (e)
        {
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.T }:
                ToggleTopView(); break;
            case InputEventKey { Pressed: true, Keycode: Key.Q }:
                _yaw += 5 * CameraKeySpeed; ApplyCamera(); break;
            case InputEventKey { Pressed: true, Keycode: Key.E }:
                _yaw -= 5 * CameraKeySpeed; ApplyCamera(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.R }:
                OpenFullReport(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.P } when Session.Watching != null:
                ReplayPlayPause(); break;
            case InputEventKey { Pressed: true, Keycode: Key.Period } when Session.Watching != null:
                ReplayStep(+1); break;
            case InputEventKey { Pressed: true, Keycode: Key.Comma } when Session.Watching != null:
                ReplayStep(-1); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.P } when Watching:
                TogglePause(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.V }:
                ToggleRulesView(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.F }:
                ToggleSightView(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.L }:
                OpenArmies(); break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space or Key.Enter or Key.KpEnter }:
                if (Decisions.ConfirmPending()) GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: >= Key.Key1 and <= Key.Key9 } k:
                if (Decisions.HotKey((int)(k.Keycode - Key.Key1))) GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.C, CtrlPressed: false } when _cpButton.Visible:
                ToggleStratagems();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.K } when _cardsButton.Visible:
                ToggleCards();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.M }:
                _mission.Collapsed = !_mission.Collapsed; break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.S, CtrlPressed: true }:
                SaveNow(SuggestedSaveName());
                GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } when _menu != null && IsInstanceValid(_menu):
                CloseMenu();
                GetViewport().SetInputAsHandled();
                break;
            case InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }:
                if (_pinned.Count > 0) CloseNewestPin();
                else if (!Decisions.Cancel()) OpenMenu();
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    // ================================================================== Command Points drawer (mockup 2B)

    private Button _cpButton = null!;
    private PanelContainer _stratagems = null!;
    private string _stratSig = "";

    private void ToggleStratagems()
    {
        _stratagems.Visible = !_stratagems.Visible;
        if (_stratagems.Visible) _cards.Visible = false;
        _stratSig = "";
        RefreshStratagems();
    }

    /// <summary>Whose stratagems: the seat whose decision is open (two players at one computer), else yours.</summary>
    private FDG.PlayerID? StratagemPlayer => Decisions.Current?.Player ?? Session.LocalPlayer;

    private void RefreshStratagems()
    {
        var info = StratagemPlayer is { } me ? StratagemBook.For(Session.Table, me) : null;
        _cpButton.Visible = info != null;
        if (info is not { } i) { _stratagems.Visible = false; return; }
        _cpButton.Text = $"{i.Cp} CP  -  {(i.Doctrine > 0 ? StratagemBook.Short(i.Doctrine) : "no doctrine yet")}";
        if (!_stratagems.Visible) return;
        Rect2 rb = _roundBox.GetGlobalRect();
        _stratagems.GlobalPosition = new Vector2(rb.Position.X, rb.End.Y + 6);
        string sig = $"{i.Cp}|{i.Doctrine}|" + string.Join(",", i.Lines.Select(l => $"{l.Affordable}{l.UsedNow}"));
        if (sig == _stratSig) return;
        _stratSig = sig;
        foreach (Node n in _stratagems.GetChildren()) { _stratagems.RemoveChild(n); n.QueueFree(); }
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(620, 0) };
        col.AddThemeConstantOverride("separation", 6);
        var head = new HBoxContainer();
        head.AddChild(HudKit.Text("YOUR STRATAGEMS", 18, HudKit.Fg, HudKit.Tracked(HudKit.Bold, 2)));
        head.AddChild(HudKit.Grow());
        head.AddChild(HudKit.Text("Each one pops up by itself when its moment comes.", 13, HudKit.Dim, HudKit.Semi));
        col.AddChild(head);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 18);
        VBoxContainer Column(string title, IEnumerable<StratagemBook.Line> lines)
        {
            var c = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            c.AddThemeConstantOverride("separation", 4);
            c.AddChild(HudKit.Text(title, 12, HudKit.Teal, HudKit.Tracked(HudKit.Bold, 2)));
            foreach (StratagemBook.Line l in lines)
            {
                bool usable = l.Affordable && !l.UsedNow;
                var row = new VBoxContainer { MouseFilter = MouseFilterEnum.Stop, Modulate = usable ? Colors.White : new Color(1, 1, 1, 0.45f),
                    TooltipText = $"{l.Stratagem.Name} ({l.Stratagem.Cost} CP) - when: {l.Stratagem.When}\n{l.Stratagem.Text}"
                        + (l.UsedNow ? "\nUsed this activation." : !l.Affordable ? "\nNot enough CP." : "") };
                row.AddThemeConstantOverride("separation", 0);
                var top = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                top.AddChild(HudKit.Text(l.Stratagem.Name, 16, HudKit.Fg, HudKit.Bold));
                top.AddChild(HudKit.Grow());
                top.AddChild(HudKit.Text($"{l.Stratagem.Cost} CP", 14, l.Affordable ? HudKit.Lime : Palette.WoundsRed, HudKit.Bold));
                row.AddChild(top);
                row.AddChild(HudKit.Text(l.Stratagem.When + (l.UsedNow ? "  -  used this activation" : ""), 12, HudKit.Dim, HudKit.Semi));
                c.AddChild(row);
            }
            return c;
        }
        if (i.Doctrine > 0) columns.AddChild(Column(CommandPoints.DoctrineName(i.Doctrine).ToUpperInvariant(), i.Lines.Where(l => l.Stratagem.Doctrine == i.Doctrine)));
        columns.AddChild(Column("UNIVERSAL", i.Lines.Where(l => l.Stratagem.Doctrine == 0)));
        col.AddChild(columns);
        _stratagems.AddChild(col);
        _stratagems.Size = Vector2.Zero;
    }

    // ================================================================== mission cards drawer

    private Button _cardsButton = null!;
    private PanelContainer _cards = null!;
    private string _cardsSig = "";

    private void ToggleCards()
    {
        _cards.Visible = !_cards.Visible;
        if (_cards.Visible) _stratagems.Visible = false;
        _cardsSig = "";
        RefreshCards();
    }

    private void RefreshCards()
    {
        FDG.Missions.MissionCardState? state = null;
        try { state = GameProgressUtilities.MissionCards(Session.Table.DataStore); } catch (Exception) { }
        bool on = state is { Game: not FDG.Missions.EMissionCardGame.Off };
        _cardsButton.Visible = on;
        if (!on) { _cards.Visible = false; return; }
        if (!_cards.Visible) return;
        Rect2 rb = _roundBox.GetGlobalRect();
        _cards.GlobalPosition = new Vector2(rb.Position.X, rb.End.Y + 6);
        PlayerID? me = StratagemPlayer;
        var players = Session.Table.Players.Objects.Where(p => p.IsFilled).ToList();
        int mySlot = players.FirstOrDefault(p => me is { } m && p.PlayerID.Equals(m))?.SlotID ?? -1;
        string sig = mySlot + "|" + string.Join(";", state!.Sides.OrderBy(k => k.Key).Select(k => $"{k.Key}:{string.Join(",", k.Value.Table)}/{string.Join(",", k.Value.Hand)}/{string.Join(",", k.Value.Hidden)}/{k.Value.Vp}"))
            + "|" + string.Join(",", state.SharedTable);
        if (sig == _cardsSig) return;
        _cardsSig = sig;
        foreach (Node n in _cards.GetChildren()) { _cards.RemoveChild(n); n.QueueFree(); }
        EGameSystem system = Session.Table.Progress.GameSystem;
        // Kai, 2026-11-25: the cards were too big. Four to a row now, and the drawer is as tall as they need.
        const float cardW = 186, cardH = 140, gap = 8;
        const int perRow = 4;
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(cardW * perRow + gap * (perRow - 1), 0) };
        col.AddThemeConstantOverride("separation", 8);
        var head = new HBoxContainer();
        head.AddChild(HudKit.Text("MISSION CARDS  -  " + FDG.Missions.MissionCardCatalog.Name(state.Game).ToUpperInvariant(), 18, HudKit.Fg, HudKit.Tracked(HudKit.Bold, 2)));
        head.AddChild(HudKit.Grow());
        head.AddChild(HudKit.Text("Hover a card to read it.", 13, HudKit.Dim, HudKit.Semi));
        col.AddChild(head);
        var look = new MissionCardView.Look(cardW, cardH);
        float need = 34;
        void Pile(string title, IEnumerable<int> cards, Func<int, bool> faceDown, bool mine)
        {
            var list = cards.ToList();
            col.AddChild(HudKit.Text(title + (list.Count == 0 ? "  -  none" : ""), 12, HudKit.Gold, HudKit.Tracked(HudKit.Bold, 2)));
            need += 24;
            if (list.Count == 0) return;
            int rows = (list.Count + perRow - 1) / perRow;
            need += rows * cardH + (rows - 1) * gap + 8;
            var row = new HFlowContainer();
            row.AddThemeConstantOverride("h_separation", 8);
            row.AddThemeConstantOverride("v_separation", 8);
            foreach (int n in list)
            {
                bool down = faceDown(n);
                if (down && !mine) { row.AddChild(MissionCardView.FaceDown("FACE DOWN", look, null)); continue; }
                FDG.Missions.MissionCardDef def = FDG.Missions.MissionCardCatalog.Card(system, n);
                row.AddChild(MissionCardView.Card(def, down ? look with { Stamp = "FACE DOWN", StampColour = MissionCardView.StampDim } : look, null));
            }
            col.AddChild(row);
        }
        if (state.Game == FDG.Missions.EMissionCardGame.TotalDomination) Pile("SHARED TABLE", state.SharedTable, _ => false, true);
        foreach (var p in players.OrderBy(p => p.SlotID == mySlot ? 0 : 1).ThenBy(p => p.SlotID))
        {
            if (!state.Sides.TryGetValue(p.SlotID, out FDG.Missions.MissionCardSide? side)) continue;
            bool mine = p.SlotID == mySlot;
            string who = mine ? "YOUR" : p.Name.ToUpperInvariant() + "'S";
            Pile($"{who} TABLE  -  {side.Vp} VP", side.Table, n => side.Hidden.Contains(n), mine);
            if (mine && side.Hand.Count > 0) Pile("YOUR HAND", side.Hand, _ => false, true);
        }
        // As tall as the cards need (counted from the rows: measuring the flow boxes before they are laid out came out
        // a sliver), up to the room under the round box; past that it scrolls.
        float room = Mathf.Min(820, GetViewportRect().Size.Y - rb.End.Y - 70);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _cards.AddChild(scroll);
        scroll.AddChild(col);
        scroll.CustomMinimumSize = new Vector2(cardW * perRow + gap * (perRow - 1) + 16, Mathf.Clamp(need, 180, room));
        _cards.Size = Vector2.Zero;
    }

    private Vector2 _rightDown;
    private Vector2 _leftDown;
    private bool _leftHeld, _aiming, _grabbing, _grabMoved;
    private Vector2? _boxFrom;
    private Panel? _box;

    /// <summary>The selection box on screen while Shift + dragging.</summary>
    private void ShowBox(Vector2 a, Vector2 b)
    {
        if (_box == null)
        {
            var style = new StyleBoxFlat { BgColor = HudKit.Lime with { A = 0.12f }, BorderColor = HudKit.Lime, BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2 };
            _box = new Panel { MouseFilter = MouseFilterEnum.Ignore };
            _box.AddThemeStyleboxOverride("panel", style);
            _hud.AddChild(_box);
        }
        _box.Position = new Vector2(Mathf.Min(a.X, b.X), Mathf.Min(a.Y, b.Y));
        _box.Size = new Vector2(Mathf.Abs(a.X - b.X), Mathf.Abs(a.Y - b.Y));
        _box.Show();
    }

    private void Pan(Vector2 screenDelta)
    {
        Vector3 right = new Vector3(1, 0, 0).Rotated(Vector3.Up, Mathf.DegToRad(_yaw));
        Vector3 fwd = new Vector3(0, 0, 1).Rotated(Vector3.Up, Mathf.DegToRad(_yaw));
        _focus += right * screenDelta.X + fwd * screenDelta.Y;
        _focus.X = Mathf.Clamp(_focus.X, -_table.W / 2 - 10, _table.W / 2 + 10);
        _focus.Z = Mathf.Clamp(_focus.Z, -_table.D / 2 - 10, _table.D / 2 + 10);
        ApplyCamera();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsVisibleInTree()) return;   // not while another screen (Settings) is open over the battle
        // WASD / arrows pan, at a speed that suits the zoom.
        Vector2 dir = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) dir.Y -= 1;
        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) dir.Y += 1;
        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) dir.X -= 1;
        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) dir.X += 1;
        if (dir != Vector2.Zero && GetViewport().GuiGetFocusOwner() is not LineEdit)
            Pan(dir * (float)delta * _distance / Horizon.DistanceScale * 0.8f * CameraKeySpeed);
    }

    /// <summary>The controller's right stick turns (x) and tilts (y) the camera; the pointer at a screen edge pans it
    /// (Kai, 2026-11-24, couch play). Same limits as the mouse drag.</summary>
    public void PadCamera(Vector2 look, Vector2 pan, double dt)
    {
        if (!IsVisibleInTree()) return;
        if (look != Vector2.Zero)
        {
            _yaw -= look.X * 150f * (float)dt;
            if (!_topView) _pitch = Mathf.Clamp(_pitch + look.Y * 80f * (float)dt * TiltDirection, 15f, 88f);
            ApplyCamera();
        }
        if (pan != Vector2.Zero)
            Pan(pan * (float)dt * _distance / Horizon.DistanceScale * 0.8f * Mathf.Clamp(Pads.Pad.Prefs.CameraSpeed, 0.25f, 3f));
    }

    /// <summary>LT held + right stick up / down on a controller: zoom in / out (Kai, 2026-11-28 - zoom moved off RT,
    /// which now opens the action wheel). <paramref name="rate"/> -1..1, negative = in.</summary>
    public void PadZoom(float rate, double dt)
    {
        if (!IsVisibleInTree() || Mathf.Abs(rate) < 0.01f) return;
        _distance = Mathf.Clamp(_distance * Mathf.Pow(1.1f, rate * (float)dt * 10f), 8f * Horizon.DistanceScale, 220f * Horizon.DistanceScale);
        ApplyCamera();
    }

    // ================================================================== controller hint strip (Kai, 2026-11-28, decision 10)

    /// <summary>What the battle is asking now, for the controller's hint strip (FdgApp Controller.PadHints picks the hints).</summary>
    public FdgRaylib.Controller.PadHintContext PadHintMoment(bool pointer)
    {
        Decision? d = Decisions.Current;
        bool confirm = d?.ConfirmText != null;
        bool back = d != null && (d.CancelLabel != null || confirm || d is ActivateDecision { Picked: not null });
        var m = d switch
        {
            null => FdgRaylib.Controller.PadMoment.BattleWait,
            ActivateDecision a => a.Picked == null ? FdgRaylib.Controller.PadMoment.Activate : FdgRaylib.Controller.PadMoment.ActivatePicked,
            ActionDecision => FdgRaylib.Controller.PadMoment.Action,
            MoveDecision => FdgRaylib.Controller.PadMoment.Move,
            ShootDecision => FdgRaylib.Controller.PadMoment.Shoot,
            PlaceDecision p => p.CanAutoPlace ? FdgRaylib.Controller.PadMoment.Deploy : FdgRaylib.Controller.PadMoment.DeployPlaced,
            _ => FdgRaylib.Controller.PadMoment.BattleOther,
        };
        return new FdgRaylib.Controller.PadHintContext(m, pointer, confirm, back);
    }

    // ================================================================== controller auto-place (Kai, 2026-11-28, decision 9)

    public bool PadCanAutoPlace => Decisions.Current is PlaceDecision { CanAutoPlace: true };

    public void PadAutoPlace()
    {
        if (Decisions.Current is PlaceDecision p) p.AutoPlace(this);
    }

    // ================================================================== controller action wheel (Kai, 2026-11-28, decision 7)

    /// <summary>Hold RT: the open decision's actions as a wheel round the picked unit - the 2x2 book actions (or Shoot /
    /// Charge / End after a move) and the "Other actions" (spells, special actions), disabled ones with their reason.
    /// While picking a unit to activate with none picked yet, the unit under the pointer is picked first.</summary>
    public IReadOnlyList<Pads.PadWheelItem>? PadWheel(Vector2 pointer, out Vector2 centre, out string? why)
    {
        centre = pointer;
        why = null;
        Decision? d = Decisions.Current;
        if (d == null) { why = "Nothing to choose right now."; return null; }
        if (d is ActivateDecision { Picked: null }) d.TableClick(this, pointer);
        if (d is ActivateDecision { Picked: null })
        {
            why = "Pick a unit first - point at one of yours (or press Y for the next ready one), then hold RT.";
            return null;
        }
        var items = new List<Pads.PadWheelItem>();
        if (d.Actions is { Count: > 0 } actions)
            foreach (ActionSlot a in actions)
                items.Add(new Pads.PadWheelItem(a.Label, a.Icon, a.Enabled, a.Tooltip, a.Dim, a.Choose));
        if (items.Count > 0 && d.Rows is { } rows)
            foreach (ChoiceRow r in rows.Where(r => r.Pick != null || !r.Enabled).Take(12 - items.Count))
                items.Add(new Pads.PadWheelItem(r.Label, r.Icon ?? d.RowIcon, r.Enabled && r.Pick != null,
                    r.Enabled ? r.Detail : r.Reason ?? "Not available.", false, r.Pick ?? (() => { })));
        if (items.Count == 0) { why = "No actions to pick here - " + d.Prompt; return null; }
        if (_selected != null && _table.UnitCentre(_selected) is { } c && !_table.Camera.IsPositionBehind(c))
            centre = _table.Camera.UnprojectPosition(c);
        return items;
    }

    // ================================================================== controller seats (Kai, 2026-11-24)

    // Two players at one computer: each controller plays its own seat.
    public int PadSeatCount => Session.HotSeat ? Session.Game.LocalPlayerIDs.Count : 0;
    public int? PadSeat => PadSeatCount > 0 && Decisions.Current?.Player is { } p && Session.Game.LocalPlayerIDs.ToList().IndexOf(p) is var i and >= 0 ? i : null;
    public string PadSeatName(int seat) => seat >= 0 && seat < PadSeatCount
        ? Session.SeatOf(Session.Game.LocalPlayerIDs.ToList()[seat])?.Name ?? $"Player {seat + 1}" : $"Player {seat + 1}";

    // ================================================================== controller targets (Kai, 2026-11-24: XCOM-style)

    private UnitID? _padTarget;

    /// <summary>What LB / RB step through: the units the open decision lets you pick (shooting targets, units to
    /// activate, charge / melee targets...), else every enemy on the table - nearest the selected unit first.</summary>
    private List<IUnit> PadTargetList()
    {
        bool Placed(IUnit u) => Alive(u) && _table.UnitCentre(u) != null;
        List<IUnit> list;
        if (Decisions.Current is ShootDecision shoot) list = shoot.Targets.Where(Placed).ToList();
        else
        {
            list = Session.Table.Units.Objects.Where(u => Placed(u) && Decisions.ListMark(u) is { Pickable: true }).ToList();
            if (list.Count == 0) list = Session.Table.Units.Objects.Where(u => Placed(u) && !Session.IsMine(u.PlayerID)).ToList();
        }
        Vector3 from = (_selected != null ? _table.UnitCentre(_selected) : null) ?? _focus;
        return list.OrderBy(u => (_table.UnitCentre(u)!.Value - from).LengthSquared()).ToList();
    }

    /// <summary>Where a unit is on screen; the camera slides to it first when it is off screen or near the edge.</summary>
    private Vector2? PadScreenOf(IUnit u)
    {
        if (_table.UnitCentre(u) is not { } c) return null;
        Vector2 view = GetViewportRect().Size;
        // The camera stays where the player put it (Kai, 2026-11-24: "it auto locks the screen to the selected unit.
        // remove it"). A unit off screen is still picked; the pointer just doesn't go to it.
        if (_table.Camera.IsPositionBehind(c)) return null;
        Vector2 sp = _table.Camera.UnprojectPosition(c);
        return new Rect2(Vector2.Zero, view).HasPoint(sp) ? sp : null;
    }

    public Vector2? PadCycle(int dir)
    {
        List<IUnit> list = PadTargetList();
        if (list.Count == 0) return null;
        int at = _padTarget is { } id ? list.FindIndex(u => u.ID.Equals(id)) : -1;
        int next = at < 0 ? (dir > 0 ? 0 : list.Count - 1) : (at + dir + list.Count) % list.Count;
        _padTarget = list[next].ID;
        return PadScreenOf(list[next]);
    }

    public Vector2? PadNextUnit()
    {
        SelectNextReady();
        _padTarget = null;
        return _selected != null ? PadScreenOf(_selected) : null;
    }

    public Vector2? PadSnap(Vector2 at)
    {
        // Only onto something the open decision can pick, so placing and moving models stays free.
        if (_table.UnitAt(at) is not { } u || !PadTargetList().Any(t => t.ID.Equals(u.ID))) return null;
        return _table.UnitCentre(u) is { } c && !_table.Camera.IsPositionBehind(c) ? _table.Camera.UnprojectPosition(c) : null;
    }

    public bool PadOverTarget(Vector2 at) => _table.UnitAt(at) is { } u && Decisions.Current != null && PadTargetList().Any(t => t.ID.Equals(u.ID));

    /// <summary>The controller cursor's aim assist pulls onto the units the open decision can pick: a box round each
    /// one's middle on screen, sized by how far away it is (Kai, 2026-11-28, decision 2).</summary>
    public IEnumerable<Rect2> PadTargetRects()
    {
        if (Decisions.Current == null) yield break;
        Vector2 view = GetViewportRect().Size;
        foreach (IUnit u in PadTargetList())
        {
            if (_table.UnitCentre(u) is not { } c || _table.Camera.IsPositionBehind(c)) continue;
            Vector2 sp = _table.Camera.UnprojectPosition(c);
            if (!new Rect2(Vector2.Zero, view).HasPoint(sp)) continue;
            // An inch of table on screen at that distance, with a floor so far units stay easy to land on.
            float inch = _table.Camera.UnprojectPosition(c + new Vector3(1f, 0, 0)).DistanceTo(sp);
            float half = Mathf.Clamp(inch * 1.4f, 14f, 60f);
            yield return new Rect2(sp - new Vector2(half, half), new Vector2(half * 2, half * 2));
        }
    }

    /// <summary>Settings -> Camera -> "Camera key speed": how fast the keyboard moves and turns the camera. The slider
    /// was saved but nothing in the Godot battle read it.</summary>
    internal static float CameraKeySpeed => Mathf.Clamp(FdgRaylib.Config.UserConfig.Current.View.CameraSpeed, 0.25f, 3f);

    /// <summary>Settings -> Camera -> "Invert tilt": -1 when on, so dragging tilts the camera the other way.</summary>
    internal static float TiltDirection => FdgRaylib.Config.UserConfig.Current.View.InvertTilt ? -1f : 1f;

    // ================================================================== clicks and hover

    private void OnLeftClick(Vector2 at)
    {
        if (Decisions.TableClick(at)) return;
        if (_table.UnitAt(at) is not { } unit) return;
        SelectUnit(unit);
        if (!Session.IsMine(unit.PlayerID)) Pin(unit);
    }

    /// <summary>Test driver only: treat this unit as hovered (a virtual display ignores a scripted pointer).</summary>
    public IUnit? TestHover { get; set; }

    private void UpdateHover(double delta)
    {
        Vector2 mouse = GetViewport().GetMousePosition();
        bool overHud = GetViewport().GuiGetHoveredControl() is { } c && c != this && c != _hud;
        IUnit? under = TestHover ?? (overHud ? null : _table.UnitAt(mouse));
        if (!overHud && !_aiming && !_grabbing) Decisions.TableHover(mouse);
        _table.ShowCursor(overHud ? null : _table.TableAt(mouse));
        if (under != null && Session.IsMine(under.PlayerID)) under = null;
        _table.HoverUnit = under?.ID;
        if (!ReferenceEquals(under, _hoverUnit))
        {
            if (_hoverUnit != null && !_pinned.ContainsKey(_hoverUnit.ID)) _table.ShowEnemyNames.Remove(_hoverUnit.ID);
            _hoverUnit = under;
            _hoverTime = 0;
            _hoverTip?.QueueFree();
            _hoverTip = null;
        }
        MarkerHover(_hoverUnit == null && !overHud ? _table.MarkerAt(mouse) : null, mouse, delta);
        if (_hoverUnit == null) return;
        _table.ShowEnemyNames.Add(_hoverUnit.ID);
        _hoverTime += delta;
        // Kai, 2026-11-10: the enemy's info comes up after the pointer rests on it for a third of a second.
        if (_hoverTip == null && _hoverTime >= 0.33)
        {
            Control info = UnitInfo(_hoverUnit, 300, "Left-click to pin");
            if (Decisions.Current?.HoverOdds(_hoverUnit) is { Count: > 0 } odds)
            {
                // The shooting odds on top (Kai, 2026-11-11).
                var stack = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                stack.AddThemeConstantOverride("separation", 2);
                for (int i = 0; i < odds.Count; i++)
                {
                    var l = HudKit.Text(odds[i], i == 0 ? 12 : i == odds.Count - 1 ? 11 : 15, i == 0 ? HudKit.Gold : i == odds.Count - 1 ? HudKit.Dim : HudKit.Fg,
                        i == 0 ? HudKit.Tracked(HudKit.Bold, 2) : HudKit.Semi);
                    l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    l.CustomMinimumSize = new Vector2(300, 0);
                    stack.AddChild(l);
                }
                stack.AddChild(HudKit.Gap(0, 8));
                stack.AddChild(info);
                info = stack;
            }
            _hoverTip = HudKit.Panel(Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.97f }; x.Border = HudKit.Enemy with { A = 0.85f }; x.Glow = HudKit.Enemy with { A = 0.25f }; }), info);
            _hoverTip.MouseFilter = MouseFilterEnum.Ignore;
            _hud.AddChild(_hoverTip);
            CallDeferred(nameof(PlaceHoverTip), mouse);
        }
    }

    // Lane 4 (2026-11-27): a marker on the table (Random Events, living spell, army terrain, forward position, Quest
    // marker) says what it is and the book's text when the pointer rests on it, like an enemy unit does.
    private FdgRaylib.Game.TableMarkers.Marker? _hoverMarker;
    private Control? _markerTip;
    private double _markerTime;

    private void MarkerHover(FdgRaylib.Game.TableMarkers.Marker? marker, Vector2 mouse, double delta)
    {
        if (!Equals(marker, _hoverMarker))
        {
            _hoverMarker = marker;
            _markerTime = 0;
            _markerTip?.QueueFree();
            _markerTip = null;
        }
        if (marker == null) return;
        _markerTime += delta;
        if (_markerTip != null || _markerTime < 0.33) return;
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 4);
        box.AddChild(HudKit.Text(marker.Label.ToUpperInvariant(), 14, HudKit.Gold, HudKit.Tracked(HudKit.Bold, 2)));
        var text = HudKit.Text(marker.Text, 13, HudKit.Fg, HudKit.Medium);
        text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        text.CustomMinimumSize = new Vector2(320, 0);
        box.AddChild(text);
        if (marker.Ring > 0)
            box.AddChild(HudKit.Text(FdgRaylib.Game.TableMarkers.RingNote(marker), 11, HudKit.Dim, HudKit.Semi));
        _markerTip = HudKit.Panel(Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.97f }; }), box);
        _markerTip.MouseFilter = MouseFilterEnum.Ignore;
        _hud.AddChild(_markerTip);
        CallDeferred(nameof(PlaceMarkerTip), mouse);
    }

    private void PlaceMarkerTip(Vector2 mouse)
    {
        if (_markerTip == null) return;
        Vector2 size = _markerTip.Size, screen = GetViewportRect().Size;
        Vector2 at = mouse + new Vector2(24, -size.Y / 2);
        if (at.X + size.X > screen.X - 10) at.X = mouse.X - size.X - 24;
        at.Y = Mathf.Clamp(at.Y, 10, screen.Y - size.Y - 10);
        _markerTip.Position = at;
    }

    private void PlaceHoverTip(Vector2 mouse)
    {
        if (_hoverTip == null) return;
        Vector2 size = _hoverTip.Size, screen = GetViewportRect().Size;
        Vector2 at = mouse + new Vector2(24, -size.Y / 2);
        if (at.X + size.X > screen.X - 10) at.X = mouse.X - size.X - 24;
        at.Y = Mathf.Clamp(at.Y, 10, screen.Y - size.Y - 10);
        _hoverTip.Position = at;
    }

    private void Pin(IUnit unit)
    {
        if (_pinned.TryGetValue(unit.ID, out FloatingPanel? open)) { open.Minimised = false; return; }
        var panel = new FloatingPanel(unit.Name, UnitInfo(unit, 290, null), HudKit.Enemy);
        panel.Closed += () => { _pinned.Remove(unit.ID); _table.ShowEnemyNames.Remove(unit.ID); };
        _hud.AddChild(panel);
        panel.Position = new Vector2(GetViewportRect().Size.X - 360, 120 + _pinned.Count * 46);
        _pinned[unit.ID] = panel;
        _table.ShowEnemyNames.Add(unit.ID);
        _hoverTip?.QueueFree();
        _hoverTip = null;
    }

    private void CloseNewestPin()
    {
        if (_pinned.Count == 0) return;
        var last = _pinned.Last();
        last.Value.QueueFree();
        _pinned.Remove(last.Key);
        _table.ShowEnemyNames.Remove(last.Key);
    }

    // ================================================================== selection

    private IUnit? _selected;
    public IUnit? SelectedUnit => _selected;

    // ================================================================== small popups

    /// <summary>A one-line note that fades after a few seconds (why a click did nothing).</summary>
    public void Toast(string text)
    {
        var l = HudKit.Text(text, 17, HudKit.Fg, HudKit.Semi, HorizontalAlignment.Center);
        var p = HudKit.Panel(Tight(10).With(x => { x.Border = HudKit.Gold; x.ContentMarginLeft = 14; x.ContentMarginRight = 14; }), l);
        p.MouseFilter = MouseFilterEnum.Ignore;
        HudKit.Place(_hud, p, LayoutPreset.CenterBottom, new Vector2(0, -150));
        var tw = p.CreateTween();
        tw.TweenInterval(2.6);
        tw.TweenProperty(p, "modulate:a", 0.0, 0.5);
        tw.TweenCallback(Callable.From(p.QueueFree));
    }

    /// <summary>Asks before something that can't be taken back.</summary>
    public void Confirm(string title, string text, string ok, Action yes, string no = "Cancel")
    {
        var d = new ConfirmationDialog { Title = title, DialogText = text, OkButtonText = ok, CancelButtonText = no };
        d.Confirmed += () => { yes(); d.QueueFree(); };
        d.Canceled += () => d.QueueFree();
        _hud.AddChild(d);
        d.PopupCentered();
    }

    /// <summary>
    /// Selects a unit: its card shows bottom-left and it is ringed on the table. The camera stays where it is
    /// (Kai, 2026-11-10: it used to jump to the unit).
    /// </summary>
    public void SelectUnit(IUnit unit)
    {
        if (_selected?.ID.Equals(unit.ID) == true) return;
        _selected = unit;
        _table.Selected = unit.ID;
        _cardSig = "";
        _armySig = "";
    }

    public void ClearSelection()
    {
        _selected = null;
        _table.Selected = null;
        _cardSig = "";
        _armySig = "";
    }

    private void SelectNextReady()
    {
        // The units the open question can take (deploying: the ones not on the table yet), else the ones yet to act.
        Func<IUnit, bool> activated = UnitActivation.Checker(Session.Table.Progress);
        var pickable = MyUnits().Where(u => Decisions.ListMark(u) is { Pickable: true }).ToList();
        var mine = pickable.Count > 0 ? pickable
            : Decisions.Current is PlaceDecision ? MyUnits().Where(u => !u.GetIsOnBattlefield() && Decisions.LastPickable.Contains(u.ID)).ToList()
            : MyUnits().Where(u => !activated(u)).ToList();
        if (mine.Count == 0) return;
        int i = _selected == null ? -1 : mine.FindIndex(u => u.ID.Equals(_selected.ID));
        SelectUnit(mine[(i + 1) % mine.Count]); Decisions.UnitPicked(mine[(i + 1) % mine.Count]);
    }

    /// <summary>
    /// Watching bots (no seat of your own): the two tabs are the two sides, named after their players, instead of an
    /// empty "your army" (Kai, 2026-11-18).
    /// </summary>
    private List<IUnit> WatchedSide(bool second)
    {
        // Two players at one computer: in seat order, so seat 1's army is the first tab.
        var withUnits = Session.Table.Units.Objects.Select(u => u.PlayerID).Distinct().ToList();
        var sides = Session.HotSeat ? Session.Seats.Select(s => s.Id).Where(withUnits.Contains).ToList()
            : withUnits.OrderBy(id => id.ToString()).ToList();
        if (sides.Count == 0) return new List<IUnit>();
        for (int i = 0; i < 2 && i < sides.Count; i++)
        {
            string name = Session.SeatOf(sides[i])?.Name.ToUpperInvariant() ?? (i == 0 ? "SIDE 1" : "SIDE 2");
            if (_armyTabs[i] != null && _armyTabs[i].Text != name)
            {
                _armyTabs[i].Text = name;
                _armyTabs[i].TooltipText = $"{Session.SeatOf(sides[i])?.Name ?? name}'s units - click one to see its card.";
            }
        }
        return Session.Table.Units.Objects.Where(u => u.PlayerID.Equals(sides[0]) != second).ToList();
    }

    private List<IUnit> MyUnits() => Session.Table.Units.Objects.Where(u => Session.IsMine(u.PlayerID)).ToList();

    // ================================================================== HUD build

    private static ChamferBox Tight(float cut = 10) => new()
    {
        Fill = HudKit.Glass, Border = HudKit.Edge, Cut = cut,
        ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 6, ContentMarginBottom = 6,
    };

    private const float Pad = 12;
    /// <summary>The top banner's width: fits between the round box and the buttons on a 1920-wide screen.</summary>
    private const float PromptWidth = 560;

    /// <summary>
    /// The title line holds about 40 characters. Kai, 2026-11-25: questions (Command Points above all) were cut off, so
    /// what they were for was lost. A long question with no hint of its own is split: the part before the first ": "
    /// (or the first sentence) is the title, the rest goes on the line underneath, in full (up to three lines).
    /// </summary>
    internal static (string Title, string Hint) SplitPrompt(string prompt, string hint)
    {
        const int fits = 40;
        if (prompt.Length <= fits) return (prompt, hint);
        foreach (string sep in new[] { ": ", "? ", ". ", " - " })
        {
            int at = prompt.IndexOf(sep, StringComparison.Ordinal);
            if (at > 0 && at + (sep == ": " ? 0 : 1) <= fits + 8)
            {
                string head = prompt[..(at + (sep == ": " || sep == " - " ? 0 : 1))].Trim();
                string rest = prompt[(at + sep.Length)..].Trim();
                // A decision with its own hint still gets its long title split (lane 3, 2026-11-27: "HOLD THE LINE AURA ON
                // AUTOMA DRONES: PICK UP TO 2 F..." was cut off): the rest of the title leads the hint line.
                return (head, hint.Length > 0 && rest.Length > 0 ? $"{char.ToUpperInvariant(rest[0])}{rest[1..]} - {hint}" : rest.Length > 0 ? char.ToUpperInvariant(rest[0]) + rest[1..] : hint);
            }
        }
        if (hint.Length > 0) return (prompt, hint);
        int cut = prompt.LastIndexOf(' ', fits);
        return (prompt[..(cut > 10 ? cut : fits)] + "...", prompt);
    }
    // The card's banner (2026-11-14) is added on top of the old 236: the stats, weapons and rules keep the room they had.
    private const float CardHeight = 236 + HudKit.PictureSize.UnitCard - 46;
    /// <summary>The actions / choices beside the card keep the card's old height whatever the picture size.</summary>
    private const float ActionHeight = 236;

    /// <summary>A rule's book wording for this game system (Army Forge's own text), or null.</summary>
    public string? RuleText(string name)
    {
        // The lobby's game, not the progress record's: that record does not exist until round 1 and answers
        // "Grimdark Future" until then - so all through set-up and deployment an Age of Fantasy, Skirmish or Quest
        // game showed Grimdark Future's wording on every rule hover (or none, for a rule only its own book has).
        string slug = FDG.GameSystemInfo.Slug(Session.Lobby.Vm.GameSystem);
        return FDG.Rules.Dispatch.OfficialRuleText.TextOrGrantedBy(name, slug, GrantersOf(name));
    }

    /// <summary>The rules on the table that hand out <paramref name="name"/> (a Director's Precision Shooter Aura gives
    /// Precision Shooter) - for a rule the book only describes through the rule that gives it (Kai, 2026-11-17).</summary>
    private IEnumerable<string> GrantersOf(string name)
    {
        if (_granters.TryGetValue(name, out List<string>? known)) return known;
        var found = Session.Table.Units.Objects
            .SelectMany(u => u.RuleDefinitions.Concat(u.Models.SelectMany(m => m.RuleDefinitions)))
            .Select(r => r.Definition).DistinctBy(d => d.Name)
            .Where(d => FdgRaylib.Rendering.RuleGlossary.GrantedBy(d).Contains(name, StringComparer.OrdinalIgnoreCase))
            .Select(d => d.Name).ToList();
        return _granters[name] = found;
    }

    private readonly Dictionary<string, List<string>> _granters = new(StringComparer.OrdinalIgnoreCase);

    private Button? _pause, _results;

    /// <summary>Every seat is a bot and this computer hosts it: the screen only watches, and may pause the game.</summary>
    private bool Watching => Session.LocalPlayer == null && Session.Lobby.Vm is FDG.Network.Connection.Lobby.LobbyViewModel_Host;

    /// <summary>
    /// The army list's two tabs are the two sides, named after their players, instead of YOUR ARMY / ENEMY: when
    /// watching bots, and when two players share this computer (Kai, 2026-11-19 - with both seats set to Player the
    /// screen held both armies under YOUR ARMY, left ENEMY empty and said YOUR TURN to both).
    /// </summary>
    private bool BothSidesByName => Watching || Session.HotSeat;

    private void TogglePause()
    {
        if (Session.Lobby.Vm is not FDG.Network.Connection.Lobby.LobbyViewModel_Host host) return;
        host.GamePaused = !host.GamePaused;
        if (_pause != null)
        {
            // Rental: the label says what pressing it does next.
            foreach (Node n in _pause.FindChildren("*", "Label", true, false))
                if (n is Label l && (l.Text.Equals("Pause", StringComparison.OrdinalIgnoreCase) || l.Text.Equals("Resume", StringComparison.OrdinalIgnoreCase)))
                    l.Text = l.Text == l.Text.ToUpperInvariant() ? (host.GamePaused ? "RESUME" : "PAUSE") : (host.GamePaused ? "Resume" : "Pause");
        }
        Toast(host.GamePaused ? "Paused - the game stops at its next move. P or Resume to carry on." : "Resumed.");
    }

    private void BuildHud()
    {
        // Top-left: round, objectives held, whose turn.
        var roundRow = new HBoxContainer();
        roundRow.AddThemeConstantOverride("separation", 10);
        var r = new VBoxContainer();
        r.AddThemeConstantOverride("separation", -6);
        r.AddChild(HudKit.Text("ROUND", 11, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 2)));
        var n = new HBoxContainer();
        _round = HudKit.Text("-", 30, HudKit.Lime, HudKit.Bold);
        _roundOf = HudKit.Text("", 18, HudKit.Dim, HudKit.Bold);
        n.AddChild(_round);
        n.AddChild(_roundOf);
        r.AddChild(n);
        roundRow.AddChild(r);
        roundRow.AddChild(new ColorRect { Color = HudKit.Edge, CustomMinimumSize = new Vector2(1, 34), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var o = new VBoxContainer();
        o.AddThemeConstantOverride("separation", 0);
        _objectiveHead = HudKit.Text("OBJECTIVES", 11, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 2));
        o.AddChild(_objectiveHead);
        _objectiveCounts = new HBoxContainer();
        _objectiveCounts.AddThemeConstantOverride("separation", 10);
        o.AddChild(_objectiveCounts);
        roundRow.AddChild(o);
        roundRow.AddChild(new ColorRect { Color = HudKit.Edge, CustomMinimumSize = new Vector2(1, 34), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        var t = new VBoxContainer();
        t.AddThemeConstantOverride("separation", -2);
        _turn = HudKit.Text("", 11, HudKit.Lime, HudKit.Tracked(HudKit.Bold, 2));
        _turnLine = HudKit.Text("", 15, HudKit.Fg, HudKit.Semi);
        t.AddChild(_turn);
        t.AddChild(_turnLine);
        roundRow.AddChild(t);
        // Command Points (Kai, 2026-11-25, mockup 2B): the CP button opens the stratagem drawer under the round box.
        _cpButton = new Button { Name = "Stratagems", Visible = false, TooltipText = "Your stratagems (C). Each one is offered by itself when its moment comes." };
        _cpButton.Pressed += ToggleStratagems;
        roundRow.AddChild(_cpButton);
        // Mission cards (Kai, 2026-11-25: "theres also no way to see what mission cards you got in game").
        _cardsButton = new Button { Name = "MissionCardsButton", Text = "Cards", Visible = false, TooltipText = "Your mission cards and the other players' (K)." };
        _cardsButton.Pressed += ToggleCards;
        roundRow.AddChild(_cardsButton);
        var roundBox = HudKit.Panel(Tight(10).With(x => { x.Accent = HudKit.Lime; x.AccentLength = 40; x.ContentMarginLeft = 12; x.ContentMarginRight = 12; }), roundRow);
        ScreenFrame.Place(this, "RoundBox", roundBox, LayoutPreset.TopLeft, new Vector2(Pad, Pad), _hud);
        _stratagems = new PanelContainer { Name = "StratagemDrawer", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _stratagems.AddThemeStyleboxOverride("panel", Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.96f }; x.Border = HudKit.Lime with { A = 0.55f };
            x.ContentMarginLeft = 16; x.ContentMarginRight = 16; x.ContentMarginTop = 12; x.ContentMarginBottom = 12; }));
        AddChild(_stratagems);
        _cards = new PanelContainer { Name = "MissionCardsDrawer", Visible = false, MouseFilter = MouseFilterEnum.Stop };
        _cards.AddThemeStyleboxOverride("panel", Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.96f }; x.Border = HudKit.Gold with { A = 0.55f };
            x.ContentMarginLeft = 16; x.ContentMarginRight = 16; x.ContentMarginTop = 12; x.ContentMarginBottom = 12; }));
        AddChild(_cards);

        // Top-centre: what the game wants right now.
        // Kai, 2026-11-24: the one long line ran under the buttons on either side. Now two short lines in a fixed
        // width: what to do, then the hint (two lines at most; hover for all of it).
        var promptRow = new VBoxContainer { CustomMinimumSize = new Vector2(PromptWidth, 0) };
        promptRow.AddThemeConstantOverride("separation", 0);
        _prompt = HudKit.Text("", 19, HudKit.Lime, HudKit.Tracked(HudKit.Bold, 2), HorizontalAlignment.Center);
        _prompt.ClipText = true; _prompt.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _prompt.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _prompt.CustomMinimumSize = new Vector2(PromptWidth, 0);
        _promptHint = HudKit.Text("", 13, HudKit.Dim, HudKit.Semi, HorizontalAlignment.Center);
        _promptHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _promptHint.MaxLinesVisible = 3;
        _promptHint.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _promptHint.CustomMinimumSize = new Vector2(PromptWidth, 0);
        _promptHint.MouseFilter = MouseFilterEnum.Stop;
        promptRow.AddChild(_prompt);
        promptRow.AddChild(_promptHint);
        var promptBox = HudKit.Panel(Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.9f }; x.Border = HudKit.Lime with { A = 0.55f }; x.ContentMarginLeft = 16; x.ContentMarginRight = 16; }), promptRow);
        ScreenFrame.Place(this, "Prompt", promptBox, LayoutPreset.CenterTop, new Vector2(0, Pad), _hud);

        // Top-right: Top view, Report, Armies, Menu.
        var menu = new HBoxContainer();
        menu.AddThemeConstantOverride("separation", 6);
        foreach (var (name, icon, label, key, act, tip) in new (string, string, string, string, Action, string)[]
        {
            ("TopView", "binoculars", "Top view", "T", ToggleTopView, "Look straight down on the whole table, and back (T)."),
            ("RulesView", "radar-sweep", "Rules view", "V", ToggleRulesView, "Show each terrain piece's rules on the table - cover, difficult, dangerous, blocking (V)."),
            ("SightView", "targeting", "Sight", "F", ToggleSightView, "What the picked unit can see: coloured = it can shoot there, dark = hidden (F)."),
            ("Report", "scroll-unfurled", "Report", "R", OpenFullReport, "The whole battle report, every activation and roll (R)."),
            ("Armies", "stack", "Armies", "L", OpenArmies, "Both armies' full lists (L)."),
            ("Menu", "hamburger-menu", "Menu", "Esc", OpenMenu, "Save, load, settings, concede or leave (Esc)."),
        })
        {
            var b = HudKit.ActionButton(name, icon, label, key, HudKit.Teal, 56, labelSize: 11);
            b.TooltipText = tip;
            b.Pressed += act;
            menu.AddChild(b);
        }
        // Kai, 2026-11-18: a pause for bot vs bot - only when this screen is watching (no seat of its own) and hosts.
        // A replay has its own play / pause on the replay bar.
        if (Watching && Session.Watching == null)
        {
            _pause = HudKit.ActionButton("Pause", "hourglass", "Pause", "P", HudKit.Teal, 56, labelSize: 11);
            _pause.TooltipText = "Pause or carry on the bots' game (P).";
            _pause.Pressed += TogglePause;
            menu.AddChild(_pause);
            menu.MoveChild(_pause, 0);
        }
        // "Look at the table" hides the Game Over card. This button - there once the game has ended - shows it again
        // (the Raylib build's "Show results"); without it Rematch, Save battle report and a campaign's Continue were
        // gone for good once the card was closed.
        _results = HudKit.ActionButton("Results", "flying-flag", "Results", "", HudKit.Teal, 56, labelSize: 11);
        _results.TooltipText = "Show or hide the Game Over card.";
        _results.Visible = false;
        _results.Pressed += () => { if (_gameOver != null && IsInstanceValid(_gameOver)) _gameOver.Visible = !_gameOver.Visible; };
        menu.AddChild(_results);
        menu.MoveChild(_results, 0);
        ScreenFrame.Place(this, "TopButtons", menu, LayoutPreset.TopRight, new Vector2(-Pad, Pad), _hud);
        _topButtons = menu;

        // Bottom-left: the selected unit, and beside it the four actions - two panels, so the actions keep their own
        // size when the card is tall (Kai, 2026-11-14: the menu next to the card "needs to be a set size").
        // Kai, 2026-11-11: one size at all times - a card that grows and shrinks from unit to unit is jarring.
        // Long weapon / rule lists and long choice lists scroll inside their half instead.
        _unitCard = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        var cardScroll = new ScrollContainer { CustomMinimumSize = new Vector2(316, CardHeight), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        cardScroll.AddChild(_unitCard);
        _unitBlock = HudKit.Panel(Tight(12).With(x => { x.Accent = HudKit.Lime; x.AccentLength = 40; x.ContentMarginLeft = 10; x.ContentMarginTop = 8; x.ContentMarginBottom = 8; }), cardScroll);
        ScreenFrame.Place(this, "UnitCard", _unitBlock, LayoutPreset.BottomLeft, new Vector2(Pad, -Pad), _hud);
        var areaScroll = new ScrollContainer { CustomMinimumSize = new Vector2(300, ActionHeight), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var area = Decisions.BuildActionArea();
        area.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        areaScroll.AddChild(area);
        _actionBlock = HudKit.Panel(Tight(12).With(x => { x.ContentMarginLeft = 10; x.ContentMarginTop = 8; x.ContentMarginBottom = 8; }), areaScroll);
        ScreenFrame.Place(this, "Actions", _actionBlock, LayoutPreset.BottomLeft, new Vector2(Pad + 340, -Pad), _hud);
        // Kai, 2026-11-18: watching bots, there is nothing to press - no Actions panel.
        if (Watching) _actionBlock.Visible = false;
        _confirmBox = HudKit.Place(_hud, Decisions.BuildConfirmBox(), LayoutPreset.CenterBottom, new Vector2(0, -170));

        // Bottom-right: mission panel over the battle report.
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 6);
        _missionBody = new VBoxContainer();
        _missionBody.AddThemeConstantOverride("separation", 4);
        _mission = new CollapsePanel("Mission", "M", "", _missionBody, 350);
        stack.AddChild(_mission);
        var rep = new VBoxContainer { CustomMinimumSize = new Vector2(350, 0) };
        rep.AddThemeConstantOverride("separation", 2);
        var rh = new HBoxContainer();
        rh.AddChild(HudKit.Heading("Battle report", 12));
        rh.AddChild(HudKit.Grow());
        rh.AddChild(HudKit.Text("R - open", 12, HudKit.Dim, HudKit.Semi));
        // A click (or A on a controller) on the heading opens the whole report.
        rh.MouseFilter = MouseFilterEnum.Stop;
        rh.TooltipText = "Open the whole battle report (R).";
        rh.GuiInput += e => { if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) OpenFullReport(); };
        rep.AddChild(rh);
        _reportRows = new VBoxContainer();
        _reportRows.AddThemeConstantOverride("separation", 1);
        rep.AddChild(_reportRows);
        _reportBox = HudKit.Panel(Tight(10).With(x => x.Fill = x.Fill with { A = 0.8f }), rep);
        stack.AddChild(_reportBox);
        ScreenFrame.Place(this, "MissionAndReport", stack, LayoutPreset.BottomRight, new Vector2(-Pad, -Pad), _hud);

        // Left: the army list, between the round box and the unit block.
        var list = new VBoxContainer { CustomMinimumSize = new Vector2(286, 0) };
        list.AddThemeConstantOverride("separation", 4);
        var head = new HBoxContainer();
        foreach (bool enemy in new[] { false, true })
        {
            var tab = new Button { Text = enemy ? "ENEMY" : "YOUR ARMY", Name = enemy ? "EnemyTab" : "ArmyTab", ToggleMode = true, ButtonPressed = !enemy,
                TooltipText = enemy ? "The other side's units - click one to see its card." : "Your units - click one to select it (on your turn, to activate it)." };
            tab.AddThemeFontSizeOverride("font_size", 13);
            tab.Pressed += () => ShowList(enemy);
            _armyTabs[enemy ? 1 : 0] = tab;
            head.AddChild(tab);
        }
        head.AddChild(HudKit.Grow());
        _armyHead = HudKit.Text("", 13, HudKit.Dim, HudKit.Semi);
        head.AddChild(_armyHead);
        list.AddChild(head);
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 300) };
        _armyRows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _armyRows.AddThemeConstantOverride("separation", 3);
        scroll.AddChild(_armyRows);
        list.AddChild(scroll);
        var listBox = HudKit.Panel(Tight(10).With(x => x.ContentMarginRight = 4), list);
        ScreenFrame.Place(this, "ArmyList", listBox, LayoutPreset.TopLeft, new Vector2(Pad, 92), _hud);
        _armyScroll = scroll;
        _armyBox = listBox;
        _roundBox = roundBox;
    }

    private Control _topButtons = null!, _reportBox = null!;

    /// <summary>Kai, 2026-11-25: LB / RB in button mode step through these, round the screen from the bottom left.</summary>
    public IReadOnlyList<(string Name, Control Panel)> PadPanels
    {
        get
        {
            var list = new List<(string, Control)> { ("Actions", _actionBlock), ("Unit card", _unitBlock), ("Army list", _armyBox), ("Round and objectives", _roundBox) };
            if (_stratagems.Visible) list.Add(("Stratagems", _stratagems));
            if (_cards.Visible) list.Add(("Mission cards", _cards));
            list.Add(("Options", _topButtons));
            list.Add(("Mission", _mission));
            list.Add(("Battle report", _reportBox));
            return list;
        }
    }

    private ScrollContainer _armyScroll = null!;
    private Control _confirmBox = null!;
    private Control _armyBox = null!, _roundBox = null!;

    // ================================================================== HUD refresh

    private void RefreshHud()
    {
        IGameProgress progress = Session.Table.Progress;
        _round.Text = progress.RoundCount?.ToString() ?? "-";
        // The Quest games have no round limit (the engine's 999 stands for "none"): the counter read "3 /999".
        int roundLimit = RoundLimit(progress);
        _roundOf.Text = roundLimit >= FDG.StateMachine.StarQuestHordeRules.NoRoundLimit ? "" : $"/{roundLimit}";

        long tp = PerfProbe.Start();
        // Objectives held, per seat colour. Rebuilt only when a count changes (perf sweep, 2026-11-15 - it used to be
        // thrown away and remade every refresh).
        var objectives = Session.Table.Objectives.Objects.ToList();
        var held = Session.Seats.Select(seat => (seat, n: objectives.Count(ob => ob.OwnerID is { } owner && owner.Equals(seat.Id)))).ToList();
        int neutral = objectives.Count(ob => ob.OwnerID == null);
        // A mission card game is won on victory points, so those are the numbers here (Kai, 2026-11-19); objectives
        // held move to the hover.
        Dictionary<PlayerID, int>? vp = VictoryPoints();
        string objSig = string.Join(",", held.Select(h => $"{h.seat.Id}:{h.seat.Name}:{h.n}:{_table.SeatColour(h.seat.Id).ToHtml()}")) + "|" + neutral
            + (vp == null ? "" : "|vp:" + string.Join(",", Session.Seats.Select(s => vp.GetValueOrDefault(s.Id))));
        if (objSig != _objectiveSig)
        {
            _objectiveSig = objSig;
            foreach (Node c in _objectiveCounts.GetChildren()) c.QueueFree();
            if (_objectiveHead != null) _objectiveHead.Text = vp != null ? "VICTORY POINTS" : "OBJECTIVES";
            if (vp != null)
            {
                foreach (var (seat, n) in held)
                {
                    int points = vp.GetValueOrDefault(seat.Id);
                    _objectiveCounts.AddChild(Points(points, _table.SeatColour(seat.Id),
                        $"{seat.Name}: {points} victory point{(points == 1 ? "" : "s")} - holds {n} objective{(n == 1 ? "" : "s")}"));
                }
            }
            else
            {
                foreach (var (seat, n) in held)
                    _objectiveCounts.AddChild(Count(n, _table.SeatColour(seat.Id), $"{seat.Name} holds {n}"));
                _objectiveCounts.AddChild(Count(neutral, new Color(0.85f, 0.88f, 0.9f), $"{neutral} held by nobody"));
            }
        }

        PerfProbe.Stop("hud.objectives", tp); tp = PerfProbe.Start();
        // Whose turn, and how many the other side still has to activate.
        IUnit? activating = progress.ActivatingUnit;
        if (activating != null)
        {
            bool mine = Session.IsMine(activating.PlayerID);
            _turn.Text = mine && !Session.HotSeat ? "YOUR TURN" : $"{Session.SeatOf(activating.PlayerID)?.Name.ToUpperInvariant() ?? "ENEMY"}'S TURN";
            _turn.AddThemeColorOverride("font_color", mine ? HudKit.Lime : HudKit.Enemy);
        }
        else _turn.Text = progress.RoundCount == null ? "SETTING UP" : "";
        var others = progress.UnactivatedUnits.Where(u => !Session.IsMine(u.PlayerID)).GroupBy(u => u.PlayerID).ToList();
        _turnLine.Text = others.Count == 0 ? "" : string.Join("  ", others.Select(g => $"{Session.SeatOf(g.Key)?.Name ?? "Enemy"}: {g.Count()} left"));

        // The prompt line.
        (string prompt, string hint) = Decisions.Prompt();
        if (prompt.Length == 0)
        {
            if (Session.EndedText != null) { prompt = "GAME OVER"; hint = Session.EndedText; }
            // Battle replays: whose activation this frame starts, and how to move through the game.
            else if (Session.Watching is { } replay)
            {
                string? whose = replay.Manifest.Frames[replay.Index].Player;
                prompt = replay.AtEnd && replay.Index > 0 ? "REPLAY - END" : $"REPLAY - {(string.IsNullOrEmpty(whose) ? "NEXT ACTIVATION" : whose + "'S TURN")}";
                hint = replay.AtEnd ? replay.Manifest.Result : "Play, or step with , and . - every move and roll as it happened.";
            }
            else if (Watching && Session.Lobby.Vm is FDG.Network.Connection.Lobby.LobbyViewModel_Host { GamePaused: true }) { prompt = "PAUSED"; hint = "P or Resume to carry on."; }
            // Kai, 2026-11-18: "Player is Activating Unit Name".
            else if (activating != null && !Session.IsMine(activating.PlayerID)) { prompt = $"{Session.SeatOf(activating.PlayerID)?.Name ?? "Enemy"} IS ACTIVATING"; hint = activating.Name; }
            else if (Session.Registry.LastAutopilotTask is { } auto) { prompt = "AUTOPILOT"; hint = $"The bot plays this part for you for now: {auto}"; }
            // Kai, 2026-11-18: between the other side's activations, say who the game is waiting on.
            else if (progress.RoundCount is int r && WaitingOn(progress) is { } who) { prompt = $"WAITING ON {who}"; hint = $"Round {r}"; }
            else if (progress.RoundCount is int r2) { prompt = $"ROUND {r2}"; hint = "Between activations - the game is working out what happens next."; }
            else { prompt = "SETTING UP"; hint = "The table is being laid out."; }
        }
        (prompt, hint) = SplitPrompt(prompt, hint);
        _prompt.Text = prompt.ToUpperInvariant();
        _prompt.TooltipText = _prompt.Text;
        // Keyboard words, or the controller's while the pad is in use (Kai, 2026-11-29: "nowhere does it say press X to confirm").
        hint = Pads.InputPrompts.Say(hint);
        _promptHint.Text = hint;
        _promptHint.TooltipText = hint;
        _promptHint.Visible = hint.Length > 0;

        // The report notes who activates (Kai, 2026-11-10: "which units activated").
        if (activating != null && !activating.ID.Equals(_lastActivating?.ID)) Session.Report.NoteActivation();
        _lastActivating = activating;

        // A decision about the other side's units shows their list.
        Decision? open = Decisions.Current;
        if (!ReferenceEquals(open, _listFollowed))
        {
            _listFollowed = open;
            if (open is IUnitPick && open.WantsEnemyList != _showEnemy) ShowList(open.WantsEnemyList);
            else if (open is ActivateDecision && _showEnemy) ShowList(false);
        }

        PerfProbe.Stop("hud.turn+prompt", tp); tp = PerfProbe.Start();
        RefreshArmy(progress); PerfProbe.Stop("hud.army", tp); tp = PerfProbe.Start();
        RefreshCard(activating); PerfProbe.Stop("hud.card", tp); tp = PerfProbe.Start();
        RefreshReport(); PerfProbe.Stop("hud.report", tp); tp = PerfProbe.Start();
        RefreshMission(progress); PerfProbe.Stop("hud.mission", tp); tp = PerfProbe.Start();
        RefreshStratagems();
        RefreshCards();

        if (ScreenFrame.Framed(this)) LayoutFromFrame();
        else LayoutByCode();
        // The confirm box stays where the code puts it: centred above the bottom edge, clear of the action buttons.
        Vector2 screen = GetViewportRect().Size;
        Vector2 cmin = _confirmBox.GetCombinedMinimumSize();
        _confirmBox.Size = cmin;
        float cx = Mathf.Max((screen.X - cmin.X) / 2, (_actionBlock.Visible ? _actionBlock.GetGlobalRect().End.X : _unitBlock.GetGlobalRect().End.X) + 16);
        _confirmBox.Position = new Vector2(Mathf.Min(cx, screen.X - cmin.X - 16), screen.Y - 170 - cmin.Y);

        PerfProbe.Stop("hud.layout", tp);
        if (Session.EndedText != null && _gameOver == null) ShowGameOver();
        if (_gameOver != null && _results is { Visible: false }) _results.Visible = true;
    }

    /// <summary>Kai's frame (Battle.tscn -> Frame) decides where panels are: the army list's scroll takes its box's height.</summary>
    private void LayoutFromFrame()
    {
        if (ScreenFrame.Slot(this, "ArmyList") is not { } slot) return;
        float want = Mathf.Max(80, slot.Size.Y - 60);
        if (Mathf.Abs(_armyScroll.CustomMinimumSize.Y - want) > 1) _armyScroll.CustomMinimumSize = new Vector2(0, want);
    }

    /// <summary>The placement written in code (no frame): the army list between the round box and the unit block.</summary>
    private void LayoutByCode()
    {
        float top = _roundBox.GetRect().End.Y + 8, bottom = _unitBlock.GetRect().Position.Y - 8;
        _armyBox.Position = new Vector2(Pad, top);
        float want = Mathf.Max(80, bottom - top - 40);
        if (Mathf.Abs(_armyScroll.CustomMinimumSize.Y - want) > 1)
        {
            _armyScroll.CustomMinimumSize = new Vector2(0, want);
            _armyBox.Size = Vector2.Zero;   // a free-placed container doesn't shrink by itself
        }

        // Free-placed panels don't shrink by themselves: keep the unit block and the confirm box at their size.
        Vector2 screen = GetViewportRect().Size;
        Vector2 min = _unitBlock.GetCombinedMinimumSize();
        if (_unitBlock.Size != min) { _unitBlock.Size = min; }
        _unitBlock.Position = new Vector2(Pad, screen.Y - Pad - min.Y);
        Vector2 amin = _actionBlock.GetCombinedMinimumSize();
        if (_actionBlock.Size != amin) _actionBlock.Size = amin;
        _actionBlock.Position = new Vector2(_unitBlock.GetRect().End.X + 6, screen.Y - Pad - amin.Y);
    }

    /// <summary>
    /// How many rounds the game lasts. Before round 1 the progress record does not exist and answers a standard game's
    /// 4, so a 6-round game (or a 12-round Horde game) read "- /4" all through deployment: the lobby's settings say.
    /// </summary>
    private int RoundLimit(IGameProgress progress)
    {
        if (progress.RoundCount != null) return progress.TotalRounds;
        var vm = Session.Lobby.Vm;
        int limit = FDG.StateMachine.HordeRules.RoundLimit(vm.GameMode);
        if (limit == GameWideConstants.NUMBER_OF_ROUNDS && vm.NumberOfRounds is int n && n > 0) return n;
        // Attack & Defend missions last 6 rounds.
        if (limit == GameWideConstants.NUMBER_OF_ROUNDS && vm.GameMode == EGameMode.Standard
            && FDG.Missions.ExtraMissionCatalog.IsAttackDefend(vm.ExtraMission)) return FDG.Missions.AttackDefend.Rounds;
        return limit;
    }

    private IUnit? _lastActivating;
    private string? _objectiveSig;
    private Decision? _listFollowed;

    private void ShowList(bool enemy)
    {
        _showEnemy = enemy;
        _armySig = "";
        _armyTabs[0].ButtonPressed = !enemy;
        _armyTabs[1].ButtonPressed = enemy;
    }

    private readonly Button[] _armyTabs = new Button[2];

    /// <summary>
    /// Each seat's victory points in a mission card game - what that game is won on - or null when this is not one
    /// (then objectives held are the score). The lobby's settings say which, as they do for the Mission panel.
    /// </summary>
    private Dictionary<PlayerID, int>? VictoryPoints()
    {
        var vm = Session.Lobby.Vm;
        // Side-missions: the game is won on VP (scored by side; each seat shows its side's).
        if (GameProgressUtilities.SideMissions(Session.Table.DataStore) is { Play: not FDG.Missions.ESideMissionPlay.Off, Chosen: true } side)
        {
            var seatsBySide = Session.Table.Players.Objects.Where(p => p.IsFilled).ToList();
            return Session.Seats.ToDictionary(s => s.Id,
                s => seatsBySide.FirstOrDefault(p => p.PlayerID.Equals(s.Id)) is { } slot ? side.Vp.GetValueOrDefault(slot.TeamNumber) : 0);
        }
        // A progressive Extra Mission (Pitched Battle, Domination...) is won on VP too (Kai, 2026-11-22).
        if (GameProgressUtilities.ExtraMission(Session.Table.DataStore) is { } mission
            && mission.Mission != FDG.Missions.EExtraMission.None && FDG.Missions.ExtraMissionCatalog.Of(mission.Mission).Progressive)
        {
            var seats = Session.Table.Players.Objects.Where(p => p.IsFilled).ToList();
            return Session.Seats.ToDictionary(s => s.Id,
                s => seats.FirstOrDefault(p => p.PlayerID.Equals(s.Id)) is { } slot ? mission.Vp.GetValueOrDefault(slot.SlotID) : 0);
        }
        if (vm.GameMode != FDG.EGameMode.Standard || vm.MissionCardGame == FDG.Missions.EMissionCardGame.Off
            || !FDG.Missions.MissionCardCatalog.Available(vm.GameSystem)) return null;
        FDG.Missions.MissionCardState? cards = GameProgressUtilities.MissionCards(Session.Table.DataStore);
        var slots = Session.Table.Players.Objects.Where(p => p.IsFilled).ToList();
        return Session.Seats.ToDictionary(s => s.Id,
            s => slots.FirstOrDefault(p => p.PlayerID.Equals(s.Id)) is { } slot && cards != null ? cards.Vp.GetValueOrDefault(slot.SlotID) : 0);
    }

    /// <summary>A seat's victory points in the round box: the number and "VP", in the seat's colour.</summary>
    private static Control Points(int n, Color c, string tip)
    {
        var h = new HBoxContainer { TooltipText = tip, MouseFilter = MouseFilterEnum.Stop };
        h.AddThemeConstantOverride("separation", 3);
        h.AddChild(HudKit.Text(n.ToString(), 20, c, HudKit.Bold));
        h.AddChild(HudKit.Text("VP", 12, c, HudKit.Bold));
        return h;
    }

    private static Control Count(int n, Color c, string tip)
    {
        var h = new HBoxContainer { TooltipText = tip, MouseFilter = MouseFilterEnum.Stop };
        h.AddThemeConstantOverride("separation", 2);
        h.AddChild(HudKit.Icon("flag-objective", 18, c));
        h.AddChild(HudKit.Text(n.ToString(), 20, c, HudKit.Bold));
        return h;
    }

    private bool _showEnemy;

    private void RefreshArmy(IGameProgress progress)
    {
        List<IUnit> mine = BothSidesByName ? WatchedSide(_showEnemy)
            : _showEnemy ? Session.Table.Units.Objects.Where(u => !Session.IsMine(u.PlayerID)).ToList() : MyUnits();
        // Before round 1 the list is the deployment list: still to place first, placed units under a divider.
        bool setup = progress.RoundCount == null;
        Func<IUnit, bool> activated = UnitActivation.Checker(progress); // the pool read once, not once per unit
        bool Done(IUnit u) => setup ? u.GetIsOnBattlefield() : activated(u);
        var ready = mine.Where(u => !Done(u) && Alive(u)).ToList();
        var done = mine.Where(u => Done(u) && Alive(u)).ToList();
        // The open decision's choices first, then the units it can't take, then the rest.
        int Order(IUnit u) => Decisions.ListMark(u) is { } m ? (m.Pickable ? 0 : 1) : 2;
        ready = ready.OrderBy(Order).ToList();
        string sig = string.Join("|", mine.Select(u => $"{u.ID.ID}:{Alive(u)}:{Done(u)}:{LeftOf(u)}:{WoundsLeft(u)}:{u.Tokens.HasToken(FDG.Rules.Foundation.TokenType.Shaken)}:{Decisions.ListMark(u)}"))
            + (_selected?.ID.ID.ToString() ?? "") + (progress.ActivatingUnit?.ID.ID.ToString() ?? "") + _showEnemy + setup;
        if (sig == _armySig) return;
        _armySig = sig;
        _armyHead.Text = setup ? $"{ready.Count} to deploy" : _showEnemy ? $"{ready.Count}/{ready.Count + done.Count} to go" : $"{ready.Count}/{ready.Count + done.Count} to go - Tab";
        // Perf sweep (2026-11-15): a row whose unit looks exactly as before is kept and moved into place; only rows
        // that changed are built again. Rebuilding all of them (pictures and all) on every activation or click was
        // the battle screen's biggest single cost on a big table.
        var keep = new Dictionary<string, Control>();
        foreach (Node c in _armyRows.GetChildren())
        {
            _armyRows.RemoveChild(c);
            if (c is Control row && row.HasMeta(RowKeyMeta) && !keep.ContainsKey((string)row.GetMeta(RowKeyMeta))) keep[(string)row.GetMeta(RowKeyMeta)] = row;
            else c.QueueFree();
        }
        Control Row(IUnit u, bool isDone)
        {
            string key = ArmyRowKey(u, isDone);
            if (keep.Remove(key, out Control? old)) return old;
            Control made = ArmyRow(u, isDone);
            made.SetMeta(RowKeyMeta, key);
            return made;
        }
        foreach (IUnit u in ready) _armyRows.AddChild(Row(u, false));
        if (done.Count > 0)
        {
            var sep = new HBoxContainer();
            sep.AddThemeConstantOverride("separation", 6);
            sep.AddChild(HudKit.Text(setup ? "DEPLOYED" : "ACTIVATED", 11, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 2)));
            sep.AddChild(new ColorRect { Color = HudKit.Edge, CustomMinimumSize = new Vector2(0, 1), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter });
            _armyRows.AddChild(sep);
            foreach (IUnit u in done) _armyRows.AddChild(Row(u, true));
        }
        foreach (Control unused in keep.Values) unused.QueueFree();
    }

    private static readonly StringName RowKeyMeta = "army_row_key";

    /// <summary>Everything an army row shows, as text: two rows with the same key look the same.</summary>
    private string ArmyRowKey(IUnit u, bool done)
    {
        bool selected = _selected?.ID.Equals(u.ID) == true;
        bool active = Session.Table.Progress.ActivatingUnit?.ID.Equals(u.ID) == true;
        bool shaken = u.Tokens.HasToken(FDG.Rules.Foundation.TokenType.Shaken);
        UnitMark? mark = Decisions.ListMark(u);
        return $"{u.ID.ID}|{u.Name}|{done}|{selected}|{active}|{shaken}|{LeftOf(u)}|{WoundsLeft(u)}|{mark?.Pickable}|{mark?.Reason}|{HudKit.LookOf(u)}"
            + $"|{Session.SeatOf(u.PlayerID)?.Faction}|{_table.SeatColour(u.PlayerID).ToHtml()}";
    }

    private static bool Alive(IUnit u) => u.Models.Any(m => m.RemainingWounds > 0);

    /// <summary>Models left, or wounds left for a single model.</summary>
    /// <summary>A multi-model unit's wounds left of its full total (Kai, 2026-11-17: "I want to know how many wounds a
    /// multi model unit has left"), or null when every model has a single wound (then models left IS wounds left).</summary>
    private static (int Left, int Max)? WoundsLeft(IUnit u)
    {
        if (u.Models.Count <= 1) return null;
        float max = u.Models.Sum(m => m.TotalWounds);
        if (max <= u.Models.Count + 0.01f) return null;
        return ((int)MathF.Ceiling(u.Models.Sum(m => Math.Max(0f, m.RemainingWounds))), (int)MathF.Round(max));
    }

    /// <summary>"3/4" for models, plus "  7/12W" when the models have more than one wound each.</summary>
    private static string CountText(IUnit u)
    {
        var (left, max, wounds) = LeftOf(u);
        if (wounds) return $"{left}/{max}W";
        return WoundsLeft(u) is { } w ? $"{left}/{max}  {w.Left}/{w.Max}W" : $"{left}/{max}";
    }

    /// <summary>
    /// Whose activation is next while nothing is being asked of this screen: the next seat after the one that just
    /// activated (seat order) that is not this computer's and still has units to activate. Null when none is.
    /// </summary>
    private string? WaitingOn(FDG.IGameProgress progress)
    {
        var left = progress.UnactivatedUnits.Select(u => u.PlayerID).ToHashSet();
        var seats = Session.Seats.Where(seat => !Session.IsMine(seat.Id) && left.Contains(seat.Id)).ToList();
        if (seats.Count == 0) return null;
        int after = _lastActivating == null ? -1 : Session.Seats.ToList().FindIndex(seat => seat.Id.Equals(_lastActivating.PlayerID));
        var ordered = Session.Seats.ToList();
        for (int i = 1; i <= ordered.Count; i++)
        {
            var seat = ordered[((after < 0 ? -1 : after) + i + ordered.Count) % ordered.Count];
            if (seats.Contains(seat)) return seat.Name;
        }
        return seats[0].Name;
    }

    private static (int Left, int Max, bool Wounds) LeftOf(IUnit u) => u.Models.Count == 1
        ? ((int)MathF.Ceiling(u.Models[0].RemainingWounds), (int)u.Models[0].TotalWounds, true)
        : (u.Models.Count(m => m.RemainingWounds > 0), u.Models.Count, false);

    private Control ArmyRow(IUnit u, bool done)
    {
        bool selected = _selected?.ID.Equals(u.ID) == true;
        bool shaken = u.Tokens.HasToken(FDG.Rules.Foundation.TokenType.Shaken);
        bool active = Session.Table.Progress.ActivatingUnit?.ID.Equals(u.ID) == true;
        float a = done ? 0.4f : 1f;
        var (left, max, wounds) = LeftOf(u);
        string faction = Session.SeatOf(u.PlayerID)?.Faction ?? "";
        var h = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        bool hero = u.RuleDefinitions.Any(r => r.RequestedName == "Hero");
        bool shoots = u.Models.FirstOrDefault()?.Weapons.Any(w => w.RangeInches > 0) == true;
        // Kai, 2026-11-14 (portrait mockup, option C): the picture is a banner at the row's left, fading under the name.
        float ph = HudKit.PictureSize.ArmyList, pw = ph * HudKit.PictureSize.BannerAspect;
        h.AddThemeConstantOverride("separation", -(int)(pw * 0.32f));
        h.AddChild(HudKit.Banner(faction, u.Name, HudKit.KindIcon(u.Name, hero, shoots, wounds ? max : 1), pw, ph, selected || active ? HudKit.Lime : _table.SeatColour(u.PlayerID), a, HudKit.LookOf(u), owner: u.PlayerID));
        var v = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center, MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 3);
        var top = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        top.AddThemeConstantOverride("separation", 4);
        var name = HudKit.OverPicture(HudKit.Text(u.Name.ToUpperInvariant(), 15, (selected || active ? HudKit.Lime : HudKit.Fg) with { A = a }, HudKit.Tracked(HudKit.Bold, 1)));
        name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        name.ClipText = true; name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        top.AddChild(name);
        if (shaken) top.AddChild(HudKit.Icon("broken-shield", 15, Palette.WoundsRed));
        if (hero) top.AddChild(HudKit.Icon("flying-flag", 15, HudKit.Gold with { A = a }));
        top.AddChild(HudKit.Text(CountText(u), 13, HudKit.Dim with { A = a }, HudKit.Semi));
        // The whole name where it fits in smaller letters (the row's text column is the list's 286 less the scroll bar,
        // the margins and the part of the picture the text does not overlap; then the icons and the count).
        float nameRoom = 286 - 12 - 9 - (pw - (int)(pw * 0.32f)) - HudKit.TextWidth(CountText(u), 13, HudKit.Semi) - 4
            - (shaken ? 19 : 0) - (hero ? 19 : 0);
        HudKit.FitText(name, nameRoom, 11);
        v.AddChild(top);
        v.AddChild(SegBar(left, max, a));
        UnitMark? mark = Decisions.ListMark(u);
        if (mark is { Pickable: false, Reason: { } why })
        {
            var reason = HudKit.Text(why, 12, Palette.WoundsRed with { A = 0.85f }, HudKit.Medium);
            reason.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            reason.CustomMinimumSize = new Vector2(10, 0);
            reason.MouseFilter = MouseFilterEnum.Ignore;
            v.AddChild(reason);
        }
        h.AddChild(v);
        var box = new ChamferBox
        {
            Fill = selected || active ? new Color(HudKit.Lime, 0.13f) : new Color(0, 0, 0, done ? 0.12f : 0.25f),
            Border = selected || active ? HudKit.Lime : mark is { Pickable: true } ? HudKit.Lime with { A = 0.55f } : shaken ? Palette.WoundsRed with { A = 0.6f } : HudKit.Edge with { A = done ? 0.2f : 0.4f },
            Accent = mark is { Pickable: true } ? HudKit.Lime : Colors.Transparent, AccentLength = mark is { Pickable: true } ? 18 : 0,
            Cut = 6, ContentMarginLeft = 1, ContentMarginRight = 8, ContentMarginTop = 1, ContentMarginBottom = 1,
        };
        var row = HudKit.Panel(box, h);
        row.MouseFilter = MouseFilterEnum.Stop;
        row.TooltipText = mark is { Pickable: true } ? "Click to pick this unit" : mark is { Reason: { } r } ? r
            : shaken ? "Shaken" : done ? "Already activated this round" : "Click to see its card";
        row.GuiInput += e => { if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) { SelectUnit(u); Decisions.UnitPicked(u); } };
        // Kai, 2026-11-14: hovering a unit in the list outlines it on the table, for as long as the pointer is on it.
        row.MouseEntered += () => _table.Highlight.Add(u.ID);
        row.MouseExited += () => _table.Highlight.Remove(u.ID);
        row.TreeExiting += () => _table.Highlight.Remove(u.ID);
        return row;
    }

    private static Control SegBar(int left, int max, float alpha)
    {
        var bar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        bar.AddThemeConstantOverride("separation", 2);
        for (int i = 0; i < Math.Min(max, 20); i++)
        {
            Color seg = i < left ? (left * 2 <= max ? Palette.WoundsRed : HudKit.Lime) : new Color(1, 1, 1, 0.12f);
            bar.AddChild(new ColorRect { Color = seg with { A = seg.A * alpha }, CustomMinimumSize = new Vector2(0, 3), SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }
        return bar;
    }

    private UnitID? _watchedActing;

    private void RefreshCard(IUnit? activating)
    {
        // Watching bots (Kai, 2026-11-19): with nothing clicked the card follows the unit that is acting, and keeps the
        // last one between activations - it used to be an empty box, there being no army of your own to fall back on.
        if (Watching && activating != null) _watchedActing = activating.ID;
        IUnit? show = _selected ?? (activating != null && (Watching || Session.IsMine(activating.PlayerID)) ? activating : null)
                      ?? (Watching && _watchedActing is { } last ? Session.Table.Units.Objects.FirstOrDefault(u => u.ID.Equals(last) && Alive(u)) : null)
                      ?? MyUnits().FirstOrDefault(Alive);
        string sig = show == null ? "" : $"{show.ID.ID}:{LeftOf(show)}:{WoundsLeft(show)}:{show.Tokens.HasToken(FDG.Rules.Foundation.TokenType.Shaken)}:{UnitActivation.HasActivated(Session.Table.Progress, show)}"
            + (show == null ? "" : string.Concat(FDG.RelicWargear.PicksOf(Session.Table.DataStore, show).Select(r => $":{r.Item}{r.Used}")));
        if (sig == _cardSig) return;
        _cardSig = sig;
        foreach (Node c in _unitCard.GetChildren()) c.QueueFree();
        if (show == null) { _unitCard.AddChild(HudKit.Text("No units yet.", 15, HudKit.Dim, HudKit.Semi)); return; }
        _unitCard.AddChild(UnitInfo(show, 300, null, HudKit.PictureSize.UnitCard));
    }

    /// <summary>A unit's card: portrait, name, status, Q / D / models, weapons, rules (with their book text).</summary>
    public Control UnitInfo(IUnit u, float width, string? hint, float pictureHeight = HudKit.PictureSize.UnitTip)
    {
        bool mine = Session.IsMine(u.PlayerID);
        Color team = _table.SeatColour(u.PlayerID);
        var col = new VBoxContainer { CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };
        col.AddThemeConstantOverride("separation", 5);
        string faction = Session.SeatOf(u.PlayerID)?.Faction ?? "";
        var (left, max, wounds) = LeftOf(u);
        bool hero = u.RuleDefinitions.Any(r => r.RequestedName == "Hero");
        bool shoots = u.Models.FirstOrDefault()?.Weapons.Any(w => w.RangeInches > 0) == true;

        // Kai, 2026-11-14 (portrait mockup, option C): with a picture, it is a banner across the card's top with the
        // name over its faded bottom; without one, the old icon row.
        Texture2D? picture = HudKit.UnitPicture(faction, u.Name, HudKit.LookOf(u), u.PlayerID);
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 8);
        if (picture == null) top.AddChild(HudKit.Portrait(null, HudKit.KindIcon(u.Name, hero, shoots, wounds ? max : 1), 46, team));
        var names = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        names.AddThemeConstantOverride("separation", -3);
        var nm = HudKit.OverPicture(HudKit.Text(u.Name.ToUpperInvariant(), 22, HudKit.Fg, HudKit.Tracked(HudKit.Bold, 1)));
        nm.ClipText = true; nm.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        names.AddChild(nm);
        names.AddChild(HudKit.OverPicture(HudKit.Text($"{faction} - {Session.SeatOf(u.PlayerID)?.Name}", 14, HudKit.Dim, HudKit.Semi)));
        top.AddChild(names);
        bool done = UnitActivation.HasActivated(Session.Table.Progress, u);
        bool shaken = u.Tokens.HasToken(FDG.Rules.Foundation.TokenType.Shaken);
        string tagText = shaken ? "SHAKEN" : !mine && !Watching ? "ENEMY" : done ? "ACTIVATED" : "READY";
        var tag = HudKit.Chip(tagText, shaken || (!mine && !Watching) ? HudKit.Enemy : done ? HudKit.Dim : HudKit.Lime, true, 12);
        tag.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        top.AddChild(tag);
        // The whole name, in smaller letters when it is a long one: the room is the card's width less the icon (no
        // picture), the status chip and the gaps.
        HudKit.FitText(nm, width - (picture == null ? 46 + 8 : 4) - (HudKit.TextWidth(tagText, 12, HudKit.Semi) + 16) - 8 - 6, 13);
        if (picture == null) col.AddChild(top);
        else
        {
            var head = new Control { CustomMinimumSize = new Vector2(width, pictureHeight), MouseFilter = MouseFilterEnum.Ignore };
            var banner = HudKit.Banner(picture, "person", 0, pictureHeight, team, down: true, frame: HudKit.FramingFor(faction, u.Name, u.PlayerID));
            banner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            head.AddChild(banner);
            top.MouseFilter = MouseFilterEnum.Ignore;
            top.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
            top.GrowVertical = GrowDirection.Begin;
            top.OffsetLeft = 2; top.OffsetBottom = -2;
            tag.SizeFlagsVertical = SizeFlags.ShrinkEnd;
            head.AddChild(top);
            col.AddChild(head);
        }

        // Three boxes fit one row; a multi-model unit with wounds has four (2.66), which pushed the card wider
        // than its slot (Kai, 2026-11-18: Hive Guardians spilling under the Actions panel) - so four go 2 x 2.
        var wl = WoundsLeft(u);
        var stats = new GridContainer { Columns = wl is null ? 3 : 2 };
        stats.AddThemeConstantOverride("h_separation", 5);
        stats.AddThemeConstantOverride("v_separation", 4);
        stats.AddChild(Stat("QUA", $"{u.Quality}+", "targeting"));
        stats.AddChild(Stat("DEF", $"{u.Defense}+", "shield"));
        stats.AddChild(Stat(wounds ? "WOUNDS" : "MODELS", $"{left}/{max}", "rally-the-troops"));
        if (wl is { } w) stats.AddChild(Stat("WOUNDS", $"{w.Left}/{w.Max}", "skull-crack"));
        col.AddChild(stats);

        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 12);
        grid.AddThemeConstantOverride("v_separation", 0);
        foreach (string h in new[] { "WEAPON", "RNG", "ATK", "AP" })
            grid.AddChild(HudKit.Text(h, 11, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 1)));
        var weapons = u.Models.Where(m => m.RemainingWounds > 0).SelectMany(m => m.Weapons)
            .GroupBy(w => (w.Name, w.RangeInches, w.Attacks, w.ArmorPenetration)).ToList();
        foreach (var g in weapons)
        {
            // Kai, 2026-11-11: a weapon's special rules show in gold under its name, each with the book's
            // wording on hover.
            var cell = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(120, 0) };
            cell.AddThemeConstantOverride("separation", -3);
            var name = HudKit.Text((g.Count() > 1 ? $"{g.Count()}x " : "") + g.Key.Name, 15, HudKit.Fg, HudKit.Semi);
            name.ClipText = true; name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            cell.AddChild(name);
            var weaponRules = g.First().RuleDefinitions.GroupBy(r => r.RequestedName).Select(x => x.First()).ToList();
            if (weaponRules.Count > 0)
            {
                var flow = new HFlowContainer();
                flow.AddThemeConstantOverride("h_separation", 6);
                foreach (var wr in weaponRules)
                {
                    var l = HudKit.Text(wr.RequestedName, 12, Palette.RuleGold, HudKit.Semi);
                    l.TooltipText = BookText(wr);
                    l.MouseFilter = MouseFilterEnum.Stop;
                    l.MouseDefaultCursorShape = CursorShape.Help;
                    flow.AddChild(l);
                }
                cell.AddChild(flow);
                name.TooltipText = string.Join("\n\n", weaponRules.Select(BookText));
                name.MouseFilter = MouseFilterEnum.Stop;
            }
            // Critical Hits (Kai, 2026-11-23, mockup 2): which table this weapon rolls on.
            if (FDG.CriticalHits.OnFor(Session.Lobby.Vm.GameSystem, Session.Lobby.Vm.AdvancedRules))
            {
                bool ranged = g.Key.RangeInches > 0, melee = !ranged || weaponRules.Any(r => r.RequestedName.StartsWith("Assault", StringComparison.OrdinalIgnoreCase));
                string table = FDG.CriticalHits.WeaponTableText(Session.Lobby.Vm.GameSystem, g.Key.Name, ranged, melee,
                    FDG.CriticalHits.TypedFor(Session.Lobby.Vm.AdvancedRules));
                name.TooltipText = string.IsNullOrEmpty(name.TooltipText) ? $"{g.Key.Name}\n\n{table}" : name.TooltipText + "\n\n" + table;
                name.MouseFilter = MouseFilterEnum.Stop;
            }
            grid.AddChild(cell);
            grid.AddChild(HudKit.Text(g.Key.RangeInches > 0 ? $"{g.Key.RangeInches:0}\"" : "-", 15, g.Key.RangeInches > 0 ? HudKit.Lime : HudKit.Dim, HudKit.Bold));
            grid.AddChild(HudKit.Text($"A{g.Key.Attacks}", 15, HudKit.Fg, HudKit.Bold));
            grid.AddChild(HudKit.Text(g.Key.ArmorPenetration > 0 ? g.Key.ArmorPenetration.ToString() : "-", 15, g.Key.ArmorPenetration > 0 ? Palette.WoundsRed : HudKit.Dim, HudKit.Bold));
        }
        col.AddChild(grid);

        // Relic Wargear (Kai, 2026-11-25, mockup board 3): the Hero's relic in gold, its words, and whether a
        // once-per-game one is still there - on every unit, yours or the enemy's.
        foreach (FDG.RelicPick relic in FDG.RelicWargear.PicksOf(Session.Table.DataStore, u))
        {
            if (!u.Models.Any(m => m.ID.ToString() == relic.Model && m.GetIsAlive())) continue;
            FDG.RelicWargear.Def? d = FDG.RelicWargear.Find(Session.Lobby.Vm.GameSystem, relic.Item);
            bool once = d?.Kind == FDG.RelicWargear.EKind.OncePerGame;
            var rv = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            rv.AddThemeConstantOverride("separation", 0);
            var rtop = new HBoxContainer();
            rtop.AddChild(HudKit.Text(FDG.RelicWargear.ItemLabel(Session.Lobby.Vm.GameSystem).ToUpperInvariant(), 11, HudKit.Gold, HudKit.Tracked(HudKit.Bold, 2)));
            rtop.AddChild(HudKit.Grow());
            rtop.AddChild(HudKit.Text(!once ? "ALWAYS ON" : relic.Used ? "USED" : "READY (ONCE)", 11, once && !relic.Used ? HudKit.Gold : HudKit.Dim, HudKit.Bold));
            rv.AddChild(rtop);
            string extra = relic.Weapon != null ? $"  on {relic.Weapon}" : relic.Choice != null ? $"  ({relic.Choice})" : "";
            rv.AddChild(HudKit.Text(relic.Item + extra, 16, HudKit.Fg, HudKit.Bold));
            if (u.Models.Count > 1) rv.AddChild(HudKit.Text("carried by " + relic.Hero, 12, HudKit.Gold, HudKit.Semi));
            if (d != null)
                rv.AddChild(HudKit.Text(d.Text, 12, HudKit.Dim, HudKit.Medium).Also(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(width - 24, 0); }));
            var rbox = HudKit.PanelBox(6);
            rbox.Border = HudKit.Gold with { A = relic.Used ? 0.4f : 1f };
            col.AddChild(HudKit.Panel(rbox, HudKit.Pad(rv, 8, 5, 8, 6)));
        }

        // Homebrew wanted posters (house rule B29): the price on a campaign unit's head - yours or the enemy's.
        if (u is FDG.UnitData wd && FDG.Campaign.StrikeUnit.FromJson(wd.StrikeUnitJson) is { WantedKills: > 0 } ws)
        {
            var wv = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            wv.AddThemeConstantOverride("separation", 0);
            int price = FDG.Campaign.CampaignWanted.Price(ws.WantedKills, FDG.Campaign.CampaignNumbers.For(Session.Lobby.Vm.GameSystem));
            wv.AddChild(HudKit.Text($"WANTED - {price} PTS", 11, Palette.WoundsRed, HudKit.Tracked(HudKit.Bold, 2)));
            wv.AddChild(HudKit.Text("Destroyed " + string.Join(", ", ws.WantedVictims), 12, HudKit.Fg, HudKit.Semi)
                .Also(l => { l.AutowrapMode = TextServer.AutowrapMode.WordSmart; l.CustomMinimumSize = new Vector2(width - 24, 0); }));
            var wbox = HudKit.PanelBox(6);
            wbox.Border = Palette.WoundsRed;
            col.AddChild(HudKit.Panel(wbox, HudKit.Pad(wv, 8, 5, 8, 6)));
        }

        var rulesFlow = new HFlowContainer();
        rulesFlow.AddThemeConstantOverride("h_separation", 4);
        rulesFlow.AddThemeConstantOverride("v_separation", 4);
        foreach (var rule in u.RuleDefinitions.GroupBy(r => r.RequestedName).Select(g => g.First()))
        {
            var chip = HudKit.Chip(rule.RequestedName, Palette.RuleGold, false, 13);
            chip.TooltipText = BookText(rule);
            chip.MouseFilter = MouseFilterEnum.Stop;
            rulesFlow.AddChild(chip);
        }
        col.AddChild(rulesFlow);
        if (hint != null) col.AddChild(HudKit.Text(hint, 12, HudKit.Dim with { A = 0.7f }, HudKit.Medium));
        return col;
    }

    /// <summary>A rule's name and the book's wording (Army Forge's own text for this game), else the engine's summary.</summary>
    private string BookText(FDG.Rules.Dispatch.ResolvedRule rule)
    {
        string bare = rule.RequestedName.Contains('(') ? rule.RequestedName[..rule.RequestedName.IndexOf('(')].Trim() : rule.RequestedName;
        string? book = RuleText(rule.Definition.Name) ?? RuleText(bare) ?? RuleText(rule.RequestedName);
        string granted = FdgRaylib.Rendering.RuleGlossary.GrantedText(FdgRaylib.Rendering.RuleGlossary.GrantedBy(rule.Definition),
            n => RuleText(n) ?? (FDG.Rules.Dispatch.CoreRuleCatalog.All.FirstOrDefault(d => string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase))?.Description is { Length: > 0 } d ? d : null));
        return (book != null ? $"{rule.RequestedName}:\n{book}" : RuleText(rule)) + granted;
    }

    private static string RuleText(FDG.Rules.Dispatch.ResolvedRule rule) =>
        rule.RequestedName + (string.IsNullOrWhiteSpace(rule.Definition.Description) ? "" : ":\n" + rule.Definition.Description);

    private static Control Stat(string label, string value, string icon)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 5);
        row.AddChild(HudKit.Icon(icon, 18, HudKit.Teal));
        row.AddChild(HudKit.Text(label, 11, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 1)));
        var v = HudKit.Text(value, 19, HudKit.Fg, HudKit.Bold);
        v.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        v.HorizontalAlignment = HorizontalAlignment.Right;
        row.AddChild(v);
        var p = HudKit.Panel(new ChamferBox { Fill = new Color(0, 0, 0, 0.3f), Border = HudKit.Edge with { A = 0.5f }, Cut = 5, ContentMarginLeft = 6, ContentMarginRight = 7, ContentMarginTop = 1, ContentMarginBottom = 1 }, row);
        p.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return p;
    }

    private void RefreshReport()
    {
        if (Session.Report.Version == _logVersion) return;
        _logVersion = Session.Report.Version;
        var blocks = BattleReport.Blocks(Session.Report.Snapshot()).Where(Worth).ToList();
        foreach (Node c in _reportRows.GetChildren()) c.QueueFree();
        FillBlocks(_reportRows, blocks.Skip(Math.Max(0, blocks.Count - 3)).ToList());
        if (_fullReport != null && IsInstanceValid(_fullReport))
        {
            foreach (Node c in _fullReportRows!.GetChildren()) c.QueueFree();
            FillBlocks(_fullReportRows, blocks);
            CallDeferred(nameof(ScrollToEnd), _fullReportScroll!);
        }
    }

    // ================================================================== report lines (hover: what they are about)

    private static string Hex(Color c) => c.ToHtml(false);
    private static string Esc(string t) => t.Replace("[", "[lb]");

    /// <summary>
    /// One report line. Unit names in their side's colour, rules / terms underlined in gold (hover = the book's
    /// wording); hovering the line rings the units it is about on the table, draws the attacker -> target arrow,
    /// and shows where a moved unit stood before (Kai, 2026-11-10). The dice behind it are the line's tooltip.
    /// </summary>
    private Control ReportRow(BattleReport.Line line, int size, bool hover = true)
    {
        Color baseColour = Color.Color8(line.Colour.R, line.Colour.G, line.Colour.B).Lerp(HudKit.Fg, 0.35f);
        var sb = new System.Text.StringBuilder();
        foreach (BattleReport.Piece piece in line.Title)
        {
            switch (piece.Kind)
            {
                case BattleReport.PieceKind.Unit when piece.Unit is { } id:
                    IUnit? u = Session.Table.Units.Objects.FirstOrDefault(x => x.ID.Equals(id));
                    Color c = u == null ? HudKit.Fg : _table.SeatColour(u.PlayerID).Lightened(0.3f);
                    sb.Append($"[url=u:{id.ID}][color=#{Hex(c)}][b]{Esc(piece.Text)}[/b][/color][/url]");
                    break;
                case BattleReport.PieceKind.Rule:
                    sb.Append($"[url=r:{Esc(piece.Hover ?? piece.Text)}][color=#{Hex(Palette.RuleGold)}]{Esc(piece.Text)}[/color][/url]");
                    break;
                case BattleReport.PieceKind.Term:
                    _terms[piece.Text] = piece.Hover ?? "";
                    sb.Append($"[url=t:{Esc(piece.Text)}][color=#{Hex(Palette.RuleGold)}]{Esc(piece.Text)}[/color][/url]");
                    break;
                default:
                    sb.Append(Esc(piece.Text));
                    break;
            }
        }
        if (line.Body.Length > 0) sb.Append($"\n[color=#{Hex(HudKit.Dim)}]{Esc(line.Body)}[/color]");
        var rich = new RichTextLabel
        {
            BbcodeEnabled = true, FitContent = true, ScrollActive = false, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(10, 0), SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass,
            MetaUnderlined = true,
        };
        rich.AddThemeFontOverride("normal_font", HudKit.Medium);
        rich.AddThemeFontOverride("bold_font", HudKit.Bold);
        rich.AddThemeFontSizeOverride("normal_font_size", size);
        rich.AddThemeFontSizeOverride("bold_font_size", size);
        rich.AddThemeColorOverride("default_color", baseColour);
        rich.Text = sb.ToString();
        if (hover)
        {
            rich.MouseEntered += () => FocusReport(line);
            rich.MouseExited += () => { if (_focused == line.Id) FocusReport(null); };
        }
        rich.MetaHoverStarted += meta => ShowMetaTip(meta.AsString());
        rich.MetaHoverEnded += _ => HideMetaTip();
        string dice = string.Join("\n", line.Rolls.Select(r => $"{r.Who}: {r.Label} ({r.Threshold}+) - "
            + (r.Faces.Count > 0 ? "rolled " + string.Join(" ", r.Faces) + " - " : "") + r.Result
            + (r.Modifiers.Count > 0 ? " [" + string.Join(", ", r.Modifiers) + "]" : "")).Concat(line.Details));
        rich.TooltipText = dice;

        var box = new ChamferBox
        {
            Fill = line.Kind switch
            {
                BattleReport.Kind.Divider => new Color(HudKit.Lime, 0.12f),
                BattleReport.Kind.Activation => new Color(1, 1, 1, 0.06f),
                _ => new Color(0, 0, 0, 0),
            },
            Border = Colors.Transparent, Cut = 4,
            ContentMarginLeft = line.Kind is BattleReport.Kind.Attack or BattleReport.Kind.Move or BattleReport.Kind.Line ? 10 : 4,
            ContentMarginRight = 4, ContentMarginTop = 1, ContentMarginBottom = 1,
            Accent = line.Kind == BattleReport.Kind.Activation && line.Player is { } who ? _table.SeatColour(who) : Colors.Transparent,
            AccentLength = 14,
        };
        var row = HudKit.Panel(box, rich);
        row.MouseFilter = MouseFilterEnum.Pass;
        if (hover)
        {
            row.MouseEntered += () => FocusReport(line);
            row.MouseExited += () => { if (_focused == line.Id) FocusReport(null); };
        }
        return row;
    }

    // ================================================================== report blocks (Kai, 2026-11-11: mockup A)

    /// <summary>Lines that only repeat what the block already says (the engine's own "X's Activation").</summary>
    private static bool Noise(BattleReport.Line l)
    {
        string text = string.Concat(l.Title.Select(p => p.Text));
        return l.Kind == BattleReport.Kind.Line && (text.EndsWith("'s Activation") || text.StartsWith("Activating"));
    }

    private static bool Worth(BattleReport.Block b) => b.Activation != null || b.Lines.Any(l => !Noise(l));

    /// <summary>Blocks with a round bar whenever the round changes.</summary>
    private void FillBlocks(VBoxContainer into, List<BattleReport.Block> blocks)
    {
        int? round = -1;
        foreach (BattleReport.Block b in blocks)
        {
            if (b.Round != round)
            {
                round = b.Round;
                var bar = new HBoxContainer();
                bar.AddThemeConstantOverride("separation", 6);
                bar.AddChild(HudKit.Text(round == null ? "SET-UP" : $"ROUND {round}", 12, HudKit.Lime, HudKit.Tracked(HudKit.Bold, 2)));
                bar.AddChild(new ColorRect { Color = HudKit.Lime with { A = 0.35f }, CustomMinimumSize = new Vector2(0, 1), SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter });
                into.AddChild(bar);
            }
            into.AddChild(ReportBlock(b));
        }
    }

    private Color SideOf(UnitID? id) =>
        id is { } u && Session.Table.Units.Objects.FirstOrDefault(x => x.ID.Equals(u)) is { } unit ? _table.SeatColour(unit.PlayerID).Lightened(0.25f) : HudKit.Fg;

    private string NameOf(UnitID? id, string? fallback = null) =>
        id is { } u && Session.Table.Units.Objects.FirstOrDefault(x => x.ID.Equals(u)) is { } unit ? unit.Name : fallback ?? "";

    /// <summary>
    /// One activation: the unit, what it did as symbols (moved / charged / held, shot, fought), then only the
    /// results - who it hit and what they lost. The dice are in the hover card; hovering also shows it on the
    /// table; clicking moves the camera there (Kai, 2026-11-11).
    /// </summary>
    private Control ReportBlock(BattleReport.Block b)
    {
        UnitID? me = b.Unit;
        var v = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 2);

        if (b.Activation != null && me is { } uid)
        {
            Color side = SideOf(uid);
            IUnit? unit = Session.Table.Units.Objects.FirstOrDefault(x => x.ID.Equals(uid));
            var top = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            top.AddThemeConstantOverride("separation", 6);
            if (unit != null)
            {
                bool hero = unit.RuleDefinitions.Any(r => r.RequestedName == "Hero");
                top.AddChild(HudKit.Portrait(Session.SeatOf(unit.PlayerID)?.Faction ?? "", unit.Name, HudKit.KindIcon(unit.Name, hero, true, 1), 26, _table.SeatColour(unit.PlayerID), look: HudKit.LookOf(unit), owner: unit.PlayerID));
            }
            var name = HudKit.Text(NameOf(uid, "?").ToUpperInvariant(), 15, side, HudKit.Tracked(HudKit.Bold, 1));
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.ClipText = true; name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            top.AddChild(name);
            // What the unit did, as symbols: moved / charged / held, then shot and / or fought.
            string move = b.Charged ? $"CHARGED {b.Moved:0}\"" : b.Moved > 0.05f ? $"MOVED {b.Moved:0}\"" : "HELD";
            top.AddChild(Did(b.Charged ? "sword-clash" : b.Moved > 0.05f ? "walk" : "shield", move, HudKit.Fg));
            if (b.Shot) top.AddChild(Did("crosshair", "SHOT", HudKit.Teal));
            if (b.Fought && !b.Charged) top.AddChild(Did("crossed-swords", "MELEE", Palette.WoundsRed));
            v.AddChild(top);
        }

        int results = 0;
        foreach (BattleReport.Line l in b.Lines.Where(l => !Noise(l)))
        {
            if (l.Attack is { } a)
            {
                bool mine = me != null && l.Attacker.Equals(me);
                var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                row.AddThemeConstantOverride("separation", 5);
                row.AddChild(HudKit.Gap(30));
                // The symbol says what happened: shot, fought, or struck back at the unit that attacked it.
                row.AddChild(HudKit.Icon(!mine && a.Melee ? "shield-reflect" : a.Melee ? "crossed-swords" : "crosshair", 15, a.Melee ? Palette.WoundsRed : HudKit.Teal));
                if (!mine) row.AddChild(HudKit.Text(NameOf(l.Attacker), 15, SideOf(l.Attacker), HudKit.Semi));
                if (!mine) row.AddChild(HudKit.Text(a.Melee ? "struck back at" : "shot", 14, HudKit.Dim, HudKit.Medium));
                row.AddChild(HudKit.Text(NameOf(l.Target, l.TargetName ?? "the target"), 15, SideOf(l.Target), HudKit.Semi));
                // Kai, 2026-11-18: always the wounds the attack dealt in total, plus the models it killed.
                float dealt = a.WoundsDealt;
                string result = dealt <= 0.01f && a.ModelsLost == 0 ? "no damage"
                    : $"{dealt:0.#} wound{(Math.Abs(dealt - 1) < 0.01f ? "" : "s")}" + (a.ModelsLost > 0 ? $", -{a.ModelsLost} model{(a.ModelsLost == 1 ? "" : "s")}" : "");
                row.AddChild(HudKit.Text(result, 15, a.ModelsLost > 0 || dealt > 0.01f ? Palette.WoundsRed : HudKit.Dim, HudKit.Bold));
                if (a.Routed) row.AddChild(HudKit.Chip("ROUTED", Palette.WoundsRed, true, 11));
                v.AddChild(row);
                // Kai, 2026-11-18 (bot vs bot): just the weapons shot, what hit, what the defence saved, and the wounds.
                if (Watching)
                {
                    var nums = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                    nums.AddChild(HudKit.Gap(50));
                    string saved = a.HasSaves ? $"  -  {a.Saves:0.#} saved" : "";
                    string died = a.ModelsLost > 0 ? $"  -  {a.ModelsLost} died" : "";
                    var text = HudKit.Text($"{a.Weapons}:  {a.Attacks:0.#} attacks  -  {a.Hits:0.#} hit{saved}  -  {a.WoundsDealt:0.#} wound{(Math.Abs(a.WoundsDealt - 1) < 0.01f ? "" : "s")} dealt{died}",
                        12, HudKit.Dim, HudKit.Medium);
                    text.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                    text.CustomMinimumSize = new Vector2(10, 0);
                    text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    nums.AddChild(text);
                    v.AddChild(nums);
                }
                results++;
            }
            else if (l.Kind == BattleReport.Kind.Move && me != null && l.Units.Contains(me.Value))
                continue;   // the header already says how far it went
            else if (Watching && Session.Watching == null && !l.Colour.Equals(BattleReport.Bad))
                continue;   // bot vs bot: only the attacks (and losses), not casts, morale, rolls (a replay shows its text lines)
            else
            {
                var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                row.AddChild(HudKit.Gap(b.Activation != null ? 30 : 0));
                var line = ReportRow(l, 13, hover: false);
                line.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                row.AddChild(line);
                v.AddChild(row);
                results++;
            }
        }
        if (results == 0 && b.Activation != null)
        {
            var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
            row.AddChild(HudKit.Gap(30));
            row.AddChild(HudKit.Text(b.Shot || b.Fought ? "" : "nothing else", 13, HudKit.Dim, HudKit.Medium));
            v.AddChild(row);
        }

        var box = new ChamferBox
        {
            Fill = new Color(0, 0, 0, 0.25f), Border = HudKit.Edge with { A = 0.35f }, Cut = 6,
            Accent = me is { } m ? SideOf(m) : Colors.Transparent, AccentLength = 16,
            ContentMarginLeft = 6, ContentMarginRight = 8, ContentMarginTop = 4, ContentMarginBottom = 4,
        };
        var panel = HudKit.Panel(box, v);
        panel.MouseFilter = MouseFilterEnum.Stop;
        int key = b.Activation?.Id ?? b.Lines.FirstOrDefault()?.Id ?? 0;
        panel.MouseEntered += () =>
        {
            box.Fill = new Color(1, 1, 1, 0.1f);
            box.Border = Colors.White with { A = 0.6f };
            FocusReport(b.Lines.Append(b.Activation).OfType<BattleReport.Line>().ToList(), key);
            ShowBlockCard(b);
        };
        panel.MouseExited += () =>
        {
            box.Fill = new Color(0, 0, 0, 0.25f);
            box.Border = HudKit.Edge with { A = 0.35f };
            if (_focused == key) FocusReport(null);
            HideBlockCard();
        };
        // Click: the camera goes to the fight (or to the unit).
        panel.GuiInput += e =>
        {
            // Right-click: keep this block's card up as a window (move / minimise / close) - Kai, 2026-11-11.
            if (e is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true }) { PinBlockCard(b); panel.AcceptEvent(); return; }
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
            BattleReport.Line? fight = b.Lines.FirstOrDefault(l => l.Attack != null);
            Vector2? at = fight != null ? Where(fight.Target, fight.ToAt) : Where(me, null);
            if (at is { } p) FocusOn(_table.World(p.X, p.Y));
        };
        return panel;
    }

    private static Control Did(string icon, string text, Color c)
    {
        var h = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        h.AddThemeConstantOverride("separation", 3);
        h.AddChild(HudKit.Icon(icon, 15, c));
        h.AddChild(HudKit.Text(text, 13, c, HudKit.Bold));
        return h;
    }

    private Control? _blockCard;
    private BattleReport.Block? _cardBlock;
    private bool _cardDice;

    /// <summary>
    /// The hover card (Kai, 2026-11-15, mockup option A): who won, then each attack as steps, then what happened
    /// after. Every die only while Alt is held.
    /// </summary>
    private void ShowBlockCard(BattleReport.Block b)
    {
        HideBlockCard();
        _cardBlock = b;
        _cardDice = Input.IsKeyPressed(Key.Alt);
        if (BlockCardBody(b, _cardDice) is not { } v) return;
        _blockCard = HudKit.Panel(Tight(8).With(x => { x.Fill = HudKit.Glass with { A = 0.97f }; x.Border = Colors.White with { A = 0.6f }; }), v);
        _blockCard.MouseFilter = MouseFilterEnum.Ignore;
        _hud.AddChild(_blockCard);
        CallDeferred(nameof(PlaceBlockCard));
    }

    /// <summary>Test driver: where the camera is, for checking the camera settings (the "camera" step).</summary>
    public string CameraState => FormattableString.Invariant($"yaw={_yaw:0.##} pitch={_pitch:0.##} distance={_distance:0.##} focus=({_focus.X:0.##};{_focus.Z:0.##})");

    /// <summary>Screenshot driver: shows a rule's hover card (as pointing at its name in the report does) and says what it reads.</summary>
    public string? DriveRuleTip(string rule)
    {
        ShowMetaTip("r:" + rule);
        return RuleText(rule);
    }

    /// <summary>Screenshot driver: shows the hover card of the latest block with a fight in it (as pointing at it does).</summary>
    public bool DriveReportCard(bool pin)
    {
        var block = BattleReport.Blocks(Session.Report.Snapshot()).LastOrDefault(x => x.Lines.Any(l => l.Attack is { Melee: true })
                    && x.Lines.Count(l => l.Attack != null) >= 2)
            ?? BattleReport.Blocks(Session.Report.Snapshot()).LastOrDefault(x => x.Lines.Any(l => l.Attack != null));
        if (block == null) return false;
        if (pin) PinBlockCard(block);
        else ShowBlockCard(block);
        return true;
    }

    private readonly Dictionary<int, FloatingPanel> _pinnedBlocks = new();

    /// <summary>A block's card as its own window; right-clicking the same block again brings that window back.</summary>
    private void PinBlockCard(BattleReport.Block b)
    {
        int key = b.Activation?.Id ?? b.Lines.FirstOrDefault()?.Id ?? 0;
        if (_pinnedBlocks.TryGetValue(key, out FloatingPanel? open) && IsInstanceValid(open)) { open.Minimised = false; return; }
        Control body = BlockCardBody(b, dice: true, pinned: true) ?? HudKit.Text("Nothing was rolled.", 14, HudKit.Dim, HudKit.Medium);
        string title = b.Unit is { } u ? NameOf(u, "Report") : "Report";
        var panel = new FloatingPanel(title, body, b.Unit is { } id ? SideOf(id) : HudKit.Teal);
        panel.Closed += () => _pinnedBlocks.Remove(key);
        _hud.AddChild(panel);
        Vector2 mouse = GetViewport().GetMousePosition();
        panel.Position = new Vector2(Mathf.Max(10, mouse.X - 460), Mathf.Clamp(mouse.Y - 200, 10, GetViewportRect().Size.Y - 420 - PopoutFloor));
        _pinnedBlocks[key] = panel;
        HideBlockCard();
    }

    private Control? BlockCardBody(BattleReport.Block b, bool dice, bool pinned = false)
    {
        ReportCard.Card? card = ReportCard.For(b, id => NameOf(id, ""));
        bool anyDice = b.Lines.Any(l => l.Rolls.Count > 0 || l.Details.Count > 0);
        if (card == null && !anyDice) return null;
        var v = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0), MouseFilter = MouseFilterEnum.Ignore };
        v.AddThemeConstantOverride("separation", 6);

        if (card != null)
        {
            Color headColour = card.HeadlineUnit is { } hu ? SideOf(hu) : HudKit.Fg;
            v.AddChild(Wrapped(card.Headline.ToUpperInvariant(), 19, headColour, HudKit.Exo(800)));
            if (card.Subline.Length > 0) v.AddChild(Wrapped(card.Subline, 15, HudKit.Fg, HudKit.Semi));
            foreach (ReportCard.AttackRow a in card.Attacks)
            {
                v.AddChild(HudKit.Gap(0, 2));
                var who = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                who.AddThemeConstantOverride("separation", 6);
                who.AddChild(HudKit.Text(a.ByName.ToUpperInvariant(), 14, a.By is { } by ? SideOf(by) : HudKit.Fg, HudKit.Bold));
                who.AddChild(HudKit.Text(a.Verb + " " + a.TargetName, 14, HudKit.Dim, HudKit.Semi));
                v.AddChild(who);
                var steps = new HFlowContainer { MouseFilter = MouseFilterEnum.Ignore };
                steps.AddThemeConstantOverride("h_separation", 5);
                steps.AddThemeConstantOverride("v_separation", 4);
                for (int i = 0; i < a.Steps.Count; i++)
                {
                    if (i > 0) steps.AddChild(HudKit.Text("->", 13, HudKit.Dim with { A = 0.6f }, HudKit.Semi).With(l => l.VerticalAlignment = VerticalAlignment.Center));
                    steps.AddChild(StepChip(a.Steps[i]));
                }
                v.AddChild(steps);
                foreach (string note in a.Notes) v.AddChild(Wrapped(note, 13, Palette.RuleGold, HudKit.Semi));
                if (a.Critical is { } crit)
                {
                    // Kai, 2026-11-23 (mockup 4): the critical, its table and the roll picked out.
                    v.AddChild(HudKit.Chip($"CRITICAL - {(crit.Picked >= 0 && crit.Picked < crit.Rows.Count ? crit.Rows[crit.Picked].Name : crit.TableName).ToUpperInvariant()}", HudKit.Lime, true, 12));
                    v.AddChild(Wrapped($"{crit.TableName} table, {crit.WeaponName} - the die: {crit.Die}", 13, HudKit.Dim, HudKit.Semi));
                    v.AddChild(CriticalTable(crit));
                    v.AddChild(Wrapped(crit.Result, 13, HudKit.Fg, HudKit.Semi));
                }
            }
            if (card.After.Count > 0)
            {
                v.AddChild(new HSeparator { MouseFilter = MouseFilterEnum.Ignore });
                foreach (ReportCard.AfterRow r in card.After)
                {
                    var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
                    row.AddThemeConstantOverride("separation", 8);
                    var text = Wrapped(r.Text, 15, HudKit.Fg, HudKit.Semi);
                    text.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                    row.AddChild(text);
                    if (r.Tag != null) row.AddChild(HudKit.Chip(r.Tag, r.Bad ? Palette.WoundsRed : HudKit.Lime, true, 12));
                    v.AddChild(row);
                }
            }
        }

        if (dice && anyDice)
        {
            v.AddChild(new HSeparator { MouseFilter = MouseFilterEnum.Ignore });
            v.AddChild(HudKit.Text("EVERY DIE", 12, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 1)));
            foreach (BattleReport.Line l in b.Lines.Where(l => l.Rolls.Count > 0 || l.Details.Count > 0))
            {
                v.AddChild(Wrapped(string.Concat(l.Title.Select(p => p.Text)), 13, l.Attack != null ? SideOf(l.Attacker) : HudKit.Fg, HudKit.Bold));
                foreach (BattleReport.Roll r in l.Rolls)
                    v.AddChild(DiceLine(r));
                foreach (string d in l.Details) v.AddChild(Wrapped("  " + d, 13, HudKit.Dim, HudKit.Medium));
            }
        }
        string foot = pinned ? "" : dice || !anyDice ? "Right-click the block to keep this open." : "Hold Alt to see every die. Right-click the block to keep this open.";
        if (foot.Length > 0) v.AddChild(HudKit.Text(foot, 12, HudKit.Dim with { A = 0.75f }, HudKit.Medium));
        return v;
    }

    /// <summary>One roll in the "every die" list, the dice that succeeded in green (Kai, 2026-11-17).</summary>
    private static RichTextLabel DiceLine(BattleReport.Roll r)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(Esc($"  {r.Who}: {r.Label} ({r.Threshold}+)  "));
        if (r.Faces.Count > 0)
        {
            IReadOnlyList<bool> ok = r.Succeeded();
            string green = Hex(HudKit.Lime), dim = Hex(HudKit.Dim.Darkened(0.35f));
            for (int i = 0; i < r.Faces.Count; i++)
                sb.Append(ok[i] ? $"[b][color=#{green}]{r.Faces[i]}[/color][/b] " : $"[color=#{dim}]{r.Faces[i]}[/color] ");
            sb.Append(" -  ");
        }
        sb.Append(Esc(r.Result));
        if (r.Modifiers.Count > 0) sb.Append(Esc("  [" + string.Join(", ", r.Modifiers) + "]"));
        var rich = new RichTextLabel
        {
            BbcodeEnabled = true, FitContent = true, ScrollActive = false, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(420, 0), MouseFilter = MouseFilterEnum.Ignore,
        };
        rich.AddThemeFontOverride("normal_font", HudKit.Medium);
        rich.AddThemeFontOverride("bold_font", HudKit.Bold);
        rich.AddThemeFontSizeOverride("normal_font_size", 13);
        rich.AddThemeFontSizeOverride("bold_font_size", 14);
        rich.AddThemeColorOverride("default_color", HudKit.Dim);
        rich.Text = sb.ToString();
        return rich;
    }

    /// <summary>One number in an attack's chain: the number big, what it counts small under it; the last one red when it hurt.</summary>
    private static Control StepChip(ReportCard.Step step)
    {
        bool hurt = step.Final && step.Hurt;
        var box = new StyleBoxFlat
        {
            BgColor = hurt ? new Color(Palette.WoundsRed, 0.18f) : new Color(1, 1, 1, 0.05f),
            BorderColor = hurt ? Palette.WoundsRed : HudKit.Edge,
            ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 2, ContentMarginBottom = 3,
        };
        box.SetBorderWidthAll(1);
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, CustomMinimumSize = new Vector2(54, 0) };
        panel.AddThemeStyleboxOverride("panel", box);
        var col = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        col.AddThemeConstantOverride("separation", -4);
        col.AddChild(HudKit.Text(step.Value, 19, hurt ? Palette.WoundsRed.Lightened(0.25f) : HudKit.Fg, HudKit.Bold, HorizontalAlignment.Center));
        col.AddChild(HudKit.Text(step.Label, 11, hurt ? Palette.WoundsRed.Lightened(0.45f) : HudKit.Dim, HudKit.Tracked(HudKit.Bold, 1), HorizontalAlignment.Center));
        panel.AddChild(col);
        return panel;
    }

    private static Label Wrapped(string s, int size, Color colour, Font font)
    {
        var l = HudKit.Text(s, size, colour, font);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(420, 0);
        return l;
    }

    /// <summary>How far above the bottom of the screen a report pop-out's bottom edge stays.</summary>
    private const float PopoutFloor = 220;

    private void PlaceBlockCard()
    {
        if (_blockCard == null || !IsInstanceValid(_blockCard)) return;
        Vector2 mouse = GetViewport().GetMousePosition(), size = _blockCard.Size, screen = GetViewportRect().Size;
        Vector2 at = new(mouse.X - size.X - 30, mouse.Y - size.Y / 2);
        if (at.X < 10) at.X = mouse.X + 30;
        // Kai, 2026-11-17: it sat at the very bottom of the screen (the report is down there). Keep its bottom edge clear
        // of the bottom strip, so it opens higher up.
        at.Y = Mathf.Clamp(at.Y, 10, Mathf.Max(10, screen.Y - size.Y - PopoutFloor));
        _blockCard.Position = at;
    }

    private void HideBlockCard()
    {
        if (_blockCard != null && IsInstanceValid(_blockCard)) _blockCard.QueueFree();
        _blockCard = null;
        _cardBlock = null;
    }

    private readonly Dictionary<string, string> _terms = new();
    private int _focused = -1;

    /// <summary>Shows on the table what a hovered report line is about (null clears it).</summary>
    private void FocusReport(BattleReport.Line? line) => FocusReport(line == null ? null : new[] { line }, line?.Id ?? -1);

    private void FocusReport(IReadOnlyList<BattleReport.Line>? report, int key)
    {
        _focused = key;
        _table.Highlight.Clear();
        if (report == null) { _table.ClearGhosts("report"); return; }
        var ghosts = new List<BattleTable.Ghost>();
        var lines = new List<BattleTable.GhostLine>();
        foreach (BattleReport.Line line in report) FocusLine(line, ghosts, lines);
        _table.SetGhosts("report", ghosts, lines);
    }

    private void FocusLine(BattleReport.Line line, List<BattleTable.Ghost> ghosts, List<BattleTable.GhostLine> lines)
    {
        foreach (UnitID id in line.Units) _table.Highlight.Add(id);
        Color gold = new(1f, 0.86f, 0.3f);
        // Where a moved unit stood before, and the path it took.
        foreach (BattleReport.Spot spot in line.MovedFrom)
            ghosts.Add(new BattleTable.Ghost(spot.X, spot.Z, Mathf.Max(0.4f, spot.Radius), new Color(1, 1, 1, 0.9f)));
        if (line.MovedFrom.Count > 0 && line.MovedTo.Count > 0)
            lines.Add(new BattleTable.GhostLine(
                new Vector2(line.MovedFrom.Average(p => p.X), line.MovedFrom.Average(p => p.Z)),
                new Vector2(line.MovedTo.Average(p => p.X), line.MovedTo.Average(p => p.Z)), new Color(1, 1, 1, 0.8f), 0.14f));
        // Attacker -> target, with an arrowhead at the target.
        Vector2? from = Where(line.Attacker, line.FromAt), to = Where(line.Target, line.ToAt);
        if (from is { } a && to is { } b && a.DistanceTo(b) > 0.5f)
        {
            lines.Add(new BattleTable.GhostLine(a, b, gold, 0.28f));
            Vector2 dir = (b - a).Normalized();
            Vector2 side = new(-dir.Y, dir.X);
            lines.Add(new BattleTable.GhostLine(b, b - dir * 1.6f + side * 0.9f, gold, 0.28f));
            lines.Add(new BattleTable.GhostLine(b, b - dir * 1.6f - side * 0.9f, gold, 0.28f));
        }
    }

    /// <summary>A unit's middle now, or where the line says it was (it may have died since).</summary>
    private Vector2? Where(UnitID? id, Position? then)
    {
        if (id is { } uid && Session.Table.Units.Objects.FirstOrDefault(u => u.ID.Equals(uid)) is { } unit && unit.GetIsOnBattlefield())
        {
            var alive = unit.Models.Where(m => m.GetIsAlive()).ToList();
            if (alive.Count > 0) return new Vector2(alive.Average(m => m.Position.x), alive.Average(m => m.Position.z));
        }
        return then is { } p ? new Vector2(p.x, p.z) : null;
    }

    private Control? _metaTip;

    /// <summary>The hover card for a word in a report line: a unit's card, a rule's book wording, a term's text.</summary>
    private void ShowMetaTip(string meta)
    {
        HideMetaTip();
        Control? body = null;
        if (meta.StartsWith("u:") && Guid.TryParse(meta[2..], out Guid uid)
            && Session.Table.Units.Objects.FirstOrDefault(u => u.ID.ID == uid) is { } unit)
            body = UnitInfo(unit, 300, null);
        else if (meta.StartsWith("r:"))
        {
            string name = meta[2..].Replace("[lb]", "[");
            body = TipText(name, RuleText(name) ?? "No book wording found for this rule.");
        }
        else if (meta.StartsWith("t:"))
        {
            string name = meta[2..].Replace("[lb]", "[");
            body = TipText(name, _terms.TryGetValue(name, out string? t) ? t : "");
        }
        if (body == null) return;
        _metaTip = HudKit.Panel(Tight(10).With(x => { x.Fill = HudKit.Glass with { A = 0.97f }; x.Border = Palette.RuleGold with { A = 0.8f }; }), body);
        _metaTip.MouseFilter = MouseFilterEnum.Ignore;
        _hud.AddChild(_metaTip);
        CallDeferred(nameof(PlaceMetaTip));
    }

    private static Control TipText(string title, string text)
    {
        var v = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0), MouseFilter = MouseFilterEnum.Ignore };
        v.AddChild(HudKit.Text(title.ToUpperInvariant(), 15, Palette.RuleGold, HudKit.Tracked(HudKit.Bold, 1)));
        var l = HudKit.Text(text, 14, HudKit.Fg, HudKit.Medium);
        l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        l.CustomMinimumSize = new Vector2(320, 0);
        v.AddChild(l);
        return v;
    }

    private void PlaceMetaTip()
    {
        if (_metaTip == null || !IsInstanceValid(_metaTip)) return;
        Vector2 mouse = GetViewport().GetMousePosition(), size = _metaTip.Size, screen = GetViewportRect().Size;
        Vector2 at = mouse + new Vector2(-size.X - 20, -size.Y / 2);
        if (at.X < 10) at.X = mouse.X + 20;
        at.Y = Mathf.Clamp(at.Y, 10, screen.Y - size.Y - 10);
        _metaTip.Position = at;
    }

    private void HideMetaTip()
    {
        if (_metaTip != null && IsInstanceValid(_metaTip)) _metaTip.QueueFree();
        _metaTip = null;
    }

    private string _missionSig = "";
    private string? _questLine;

    /// <summary>The Mission panel's campaign lines: the relic quest (house rule B28) and every live poster (B29).</summary>
    private List<string> CampaignLines()
    {
        var lines = new List<string>();
        if (Session.Lobby.ArmyCampaign is { ExtraMission: FDG.Missions.EExtraMission.RelicHunt } launch)
        {
            _questLine ??= FdgRaylib.Quest.StrikeTeamFiles.Load(launch.CampaignPath) is { } army
                && FDG.Campaign.CampaignRelicQuest.QuestHero(army) is { } hero
                    ? $"QUEST - {hero.Name} seeks a relic: win the mission and keep {hero.Name} alive."
                    : "";
            if (_questLine.Length > 0) lines.Add(_questLine);
        }
        var n = FDG.Campaign.CampaignNumbers.For(Session.Lobby.Vm.GameSystem);
        foreach (FDG.UnitData u in Session.Table.Units.Objects.OfType<FDG.UnitData>())
            if (u.GetIsAlive() && FDG.Campaign.StrikeUnit.FromJson(u.StrikeUnitJson) is { WantedKills: > 0 } sh)
                lines.Add(FDG.Campaign.CampaignWanted.Poster(FDG.Campaign.CampaignVeterans.Title(u.Name, sh.Nickname), sh, n));
        return lines;
    }

    private void RefreshMission(IGameProgress progress)
    {
        // Rebuilt only when something on it changes: the HUD refreshes several times a second, and a button rebuilt
        // between press and release never fires.
        var concedeSeats = ConcedeSeats();
        // RoundLimit, not progress.TotalRounds: before round 1 that always says 4, so a 6-round game's set-up read
        // "Ends after round 4." here while the round counter beside it read "/6".
        int lastRound = RoundLimit(progress);
        // Horde and the Quest games have panels of their own (Kai, 2026-11-19 - FdgApp ModePanel decides what is on them).
        List<ModePanel.Row>? modeRows = ModePanel.For(Session.Table, Session.Lobby.Vm.GameSystem, Session.Lobby.Vm.GameMode, Session.Game.LocalPlayerIDs, Session.Lobby.Vm.AdvancedRules);
        Dictionary<PlayerID, int>? vpNow = VictoryPoints();
        string sig = $"{lastRound}|{progress.RoundCount}|{Session.Lobby.Vm.MissionCardGame}|"
            + string.Join(",", progress.Scores.Select(x => x.ObjectiveCount)) + "|"
            + string.Join(",", concedeSeats.Select(c => $"{c.Conceded}{c.Pending}")) + "|"
            + (vpNow == null ? "" : string.Join(",", vpNow.Values)) + "|" + ModePanel.Signature(modeRows)
            + "|" + string.Join(",", CampaignLines());
        if (sig == _missionSig) return;
        _missionSig = sig;
        // Removed now, not at the end of the frame: a new button can't take the name of one still waiting to go.
        foreach (Node c in _missionBody.GetChildren()) { _missionBody.RemoveChild(c); c.QueueFree(); }
        var vm = Session.Lobby.Vm;
        if (modeRows != null)
        {
            foreach (ModePanel.Row row in modeRows)
            {
                var (size, colour, font) = row.Style switch
                {
                    ModePanel.EStyle.Title => (16, HudKit.Fg, HudKit.Bold),
                    ModePanel.EStyle.Book => (12, HudKit.Dim, HudKit.Medium),
                    ModePanel.EStyle.Dim => (13, HudKit.Dim, HudKit.Semi),
                    ModePanel.EStyle.Good => (14, HudKit.Lime, HudKit.Semi),
                    ModePanel.EStyle.Warn => (14, HudKit.Gold, HudKit.Semi),
                    _ => (14, HudKit.Fg, HudKit.Semi),
                };
                var label = HudKit.Text(row.Text, size, colour, font);
                label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                label.CustomMinimumSize = new Vector2(10, 0);
                if (row.Tip != null) { label.TooltipText = row.Tip; label.MouseFilter = MouseFilterEnum.Stop; }
                _missionBody.AddChild(label);
            }
            AddConcede(concedeSeats, progress.RoundCount);
            _mission.SetSummary(string.Join("  -  ", modeRows.Where(r => r.Style != ModePanel.EStyle.Book).Skip(1).Take(2).Select(r => r.Text)));
            return;
        }
        // The standard game's text only fits a standard game. Horde and the Quest games are not won by holding objectives
        // (Horde's book: the mission ends when the defenders are all Shaken or destroyed, every objective is destroyed, or
        // round 12 is finished), the Quest games have no round limit, and the Mission Cards only apply as the engine says
        // (MissionCardGame.IsOn: picked, a standard game, a system that has them) - a card game left over in the lobby's
        // settings put "Battle of Wits ... Ends after round 999. Most victory points wins." on a Star Quest Horde game.
        // Those modes name themselves and keep to a real round limit until they have panels of their own.
        bool standard = vm.GameMode == FDG.EGameMode.Standard;
        bool cards = standard && vm.MissionCardGame != FDG.Missions.EMissionCardGame.Off
            && FDG.Missions.MissionCardCatalog.Available(vm.GameSystem);
        string title = vm.GameMode == FDG.EGameMode.Horde ? FdgRaylib.Lobby.LobbySession.ModeLabel(vm.GameMode)
            : !standard ? FDG.GameSystemInfo.ModeLabel(vm.GameMode, vm.GameSystem)
            : cards ? FDG.Missions.MissionCardCatalog.Name(vm.MissionCardGame) : "Seize objectives";
        string ends = lastRound >= FDG.StateMachine.StarQuestHordeRules.NoRoundLimit ? "" : $"Ends after round {lastRound}.";
        string won = !standard ? "" : cards ? "Most victory points wins." : "Most objectives held wins.";
        _missionBody.AddChild(HudKit.Text(title, 16, HudKit.Fg, HudKit.Bold));
        if (ends.Length + won.Length > 0)
            _missionBody.AddChild(HudKit.Text((ends + " " + won).Trim(), 13, HudKit.Dim, HudKit.Semi));
        var scores = progress.Scores;
        Dictionary<PlayerID, int>? vp = VictoryPoints();
        string summary = string.Join("  -  ", Session.Seats.Select(s => vp != null ? $"{s.Name} {vp.GetValueOrDefault(s.Id)} VP"
            : $"{s.Name} {scores.FirstOrDefault(x => x.PlayerID.Equals(s.Id)).ObjectiveCount}"));
        foreach (GameSession.Seat s in Session.Seats)
        {
            int n = scores.FirstOrDefault(x => x.PlayerID.Equals(s.Id)).ObjectiveCount;
            string line = vp != null ? $"{s.Name}: {vp.GetValueOrDefault(s.Id)} VP  ({n} objective{(n == 1 ? "" : "s")} held)"
                : $"{s.Name}: {n} objective{(n == 1 ? "" : "s")}";
            _missionBody.AddChild(HudKit.Text(line, 15, _table.SeatColour(s.Id), HudKit.Semi));
        }
        // Homebrew campaign add-ons (house rules B28, B29): the relic quest and the live wanted posters.
        foreach (string line in CampaignLines())
        {
            var l = HudKit.Text(line, 13, line.StartsWith("QUEST") ? HudKit.Gold : Palette.WoundsRed, HudKit.Semi);
            l.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            l.CustomMinimumSize = new Vector2(10, 0);
            _missionBody.AddChild(l);
        }
        AddConcede(concedeSeats, progress.RoundCount);
        _mission.SetSummary(summary);
    }

    private sealed record ConcedeSeat(GameSession.Seat Seat, bool Conceded, bool Pending);

    /// <summary>This machine's players in a campaign mission (the only games the book lets you concede), else none.</summary>
    private List<ConcedeSeat> ConcedeSeats()
    {
        var table = Session.Table;
        if (table.Progress.GameMode != FDG.EGameMode.Standard || !FDG.Stages.CampaignEventRunner.IsCampaignGame(table) || Session.EndedText != null)
            return new List<ConcedeSeat>();
        return Session.Seats.Where(s => s.Local && !s.Bot)
            .Select(s => new ConcedeSeat(s, FDG.Stages.CampaignMissionLength.HasConceded(table, s.Id), BattleResolvers.Concede.Has(s.Id)))
            .ToList();
    }

    /// <summary>
    /// #466 in Godot: Concede the mission (Raylib's Mission-tab button, Kai 2026-11-06 - "a button, not a question every
    /// round"). It takes effect at the start of the next round and can be taken back until then. The confirm uses Kai's
    /// own surrender wording.
    /// </summary>
    private void AddConcede(List<ConcedeSeat> seats, int? round)
    {
        int next = (round ?? 0) + 1;
        foreach (ConcedeSeat c in seats)
        {
            string who = seats.Count > 1 ? $" ({c.Seat.Name})" : "";
            if (c.Conceded)
                _missionBody.AddChild(HudKit.Text($"You conceded this mission{who}.", 14, HudKit.Dim, HudKit.Semi));
            else if (c.Pending)
            {
                _missionBody.AddChild(HudKit.Text($"Conceding at the start of round {next}{who}.", 14, HudKit.Gold, HudKit.Semi));
                var back = Ui.Button("Take it back", () => BattleResolvers.Concede.Set(c.Seat.Id, false), "Keep fighting - nothing happens at the start of the round.");
                back.Name = "TakeBackConcede";
                _missionBody.AddChild(back);
            }
            else
            {
                var b = Ui.Button($"Concede the mission{who}", () => Confirm(ConcedeDecision.SurrenderTitle,
                    "At the start of the next round your army leaves the table and you lose the mission. Units that leave don't count as casualties. You can take it back until the round starts.",
                    ConcedeDecision.SurrenderYes, () => BattleResolvers.Concede.Set(c.Seat.Id, true), ConcedeDecision.SurrenderNo),
                    "Give up this mission. Takes effect at the start of the next round.");
                b.Name = "ConcedeMission";
                _missionBody.AddChild(b);
            }
        }
    }

    // ================================================================== panels

    private FloatingPanel? _fullReport, _armiesPanel;
    private VBoxContainer? _fullReportRows;
    private ScrollContainer? _fullReportScroll;

    /// <summary>The whole report (R). Only ever one: R or the button again brings the open one back.</summary>
    private void OpenFullReport()
    {
        if (_fullReport != null && IsInstanceValid(_fullReport)) { _fullReport.Minimised = false; return; }
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(560, 520), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 2);
        FillBlocks(rows, BattleReport.Blocks(Session.Report.Snapshot()).Where(Worth).ToList());
        scroll.AddChild(rows);
        _fullReport = new FloatingPanel("Battle report", scroll, HudKit.Teal);
        _fullReport.Closed += () => { _fullReport = null; FocusReport(null); };
        _fullReportRows = rows;
        _fullReportScroll = scroll;
        _hud.AddChild(_fullReport);
        _fullReport.Position = new Vector2(GetViewportRect().Size.X / 2 - 290, 90);
        CallDeferred(nameof(ScrollToEnd), scroll);
    }

    private static void ScrollToEnd(ScrollContainer s) { s.SetMeta(OprGodot.Hud.ScrollKeeper.Skip, true); s.ScrollVertical = (int)s.GetVScrollBar().MaxValue; }

    /// <summary>Both armies (L). Only ever one open.</summary>
    private void OpenArmies()
    {
        if (_armiesPanel != null && IsInstanceValid(_armiesPanel)) { _armiesPanel.Minimised = false; return; }
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 8);
        foreach (GameSession.Seat seat in Session.Seats)
        {
            v.AddChild(HudKit.Text(seat.Name.ToUpperInvariant(), 16, _table.SeatColour(seat.Id), HudKit.Tracked(HudKit.Bold, 2)));
            foreach (IUnit u in Session.Table.Units.Objects.Where(u => u.PlayerID.Equals(seat.Id)))
            {
                var (left, max, wounds) = LeftOf(u);
                v.AddChild(HudKit.Text($"{u.Name}  -  Q{u.Quality}+ D{u.Defense}+  -  {(wounds ? $"{left}/{max} wounds" : $"{left}/{max} models" + (WoundsLeft(u) is { } wl ? $", {wl.Left}/{wl.Max} wounds" : ""))}", 14,
                    Alive(u) ? HudKit.Fg : HudKit.Dim, HudKit.Semi));
            }
        }
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(480, 520), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        scroll.AddChild(v);
        _armiesPanel = new FloatingPanel("Army lists", scroll, HudKit.Teal);
        _armiesPanel.Closed += () => _armiesPanel = null;
        _hud.AddChild(_armiesPanel);
        _armiesPanel.Position = new Vector2(GetViewportRect().Size.X / 2 - 250, 90);
    }

    // ================================================================== Esc menu, saving

    private Control? _menu;

    /// <summary>
    /// The in-game menu (Esc): Resume, Save game, Load game, Settings, Main menu, Quit. Saving writes to the Saved
    /// Games folder under a name you can change; Ctrl+S saves straight away under the suggested name.
    /// </summary>
    private void OpenMenu()
    {
        if (_menu != null && IsInstanceValid(_menu)) { CloseMenu(); return; }
        var veil = new ColorRect { Color = new Color(0, 0, 0, 0.55f), MouseFilter = MouseFilterEnum.Stop, Name = "EscMenu" };
        veil.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var v = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
        v.AddThemeConstantOverride("separation", 10);
        v.AddChild(HudKit.Text("MENU", 34, HudKit.Lime, HudKit.Exo(800), HorizontalAlignment.Center));
        Button Big(string text, Action go, string tip, string variation = "BackButton")
        {
            var b = Ui.Button(text, go, tip, variation);
            b.Name = "Menu" + new string(text.Where(char.IsLetterOrDigit).ToArray());
            b.CustomMinimumSize = new Vector2(0, 48);
            v.AddChild(b);
            return b;
        }
        Big("Resume  (Esc)", CloseMenu, "Back to the game.", "CommitButton").Name = "MenuResume";

        // Save: a name box (pre-filled), then Save.
        bool canSave = Session.Lobby.Vm.HasHostPrivileges && Session.Table.Progress.RoundCount != null && Session.Watching == null;
        var saveRow = new HBoxContainer();
        saveRow.AddThemeConstantOverride("separation", 8);
        var name = new LineEdit { Text = SuggestedSaveName(), SizeFlagsHorizontal = SizeFlags.ExpandFill, Editable = canSave, Name = "SaveName",
            TooltipText = "The save's name in Load Game. Save keeps the game here to carry on later." };
        var save = Ui.Button("Save game", () => SaveNow(name.Text), canSave ? "Save this game to the Saved Games folder (Ctrl+S saves straight away)."
            : !Session.Lobby.Vm.HasHostPrivileges ? "Only the host can save the game." : "Saving opens once round 1 starts (a game saved during set-up can't be resumed).", "CommitButton");
        save.Disabled = !canSave;
        save.Name = "MenuSave";
        name.TextSubmitted += t => { if (canSave) SaveNow(t); };
        saveRow.AddChild(name);
        saveRow.AddChild(save);
        v.AddChild(saveRow);

        // Pause & resume (homebrew, Kai 2026-11-27): with friends, anyone can stop the game for now - the host saves it.
        if (Session.WithFriends)
        {
            string? why = Session.PauseProblem;
            var pause = Big("Pause for everyone", () => Confirm("Pause the game for everyone?",
                    "The host saves it and the game stops on every screen. To carry on later the host opens it from Load Game and everyone joins again - each player goes back into their own seat.",
                    "Pause", () => { CloseMenu(); Session.PauseForEveryone(Session.SeatOf(Session.LocalPlayer ?? default)?.Name ?? "a player"); }, "Keep playing"),
                why ?? "Stop for now and carry on another day, with everyone back in their own seat.");
            pause.Disabled = why != null;
            pause.Name = "MenuPauseForEveryone";
        }

        Big("Load game", () => Leave("Load another game?", () => App.I.Later(() => App.I.Open<LoadGameScreen>(Scenes.LoadGame))),
            "Pick a saved game to carry on. This game ends - save it first if you want to come back to it.");
        Big("Settings", () => { CloseMenu(); App.I.Open<SettingsScreen>(Scenes.Settings); }, "Your name, display, camera and sound settings.");
        Big("Rules Guide", () =>
        {
            CloseMenu();
            var sys = Session.Lobby.Vm.GameSystem;
            App.I.Open<HowTo.RulesGuideScreen>(Scenes.RulesGuide, g => { g.System = FdgRaylib.Tutorial.HowToPlay.Teaches(sys) ? sys : FDG.EGameSystem.GrimdarkFuture; g.FromBattle = true; });
        }, "The core rules lesson by lesson, with pictures. Back returns to this game.").Name = "MenuRulesGuide";
        if (_coach != null)
            Big("Leave the practice battle", () => Leave("Leave the practice battle?", () => { }, toHowToPlay: true),
                "Back to How to Play. Lessons you finished are saved.");
        else if (Session.Campaign != null || Session.ArmyCampaign != null)
            Big("Return to campaign", () => Leave("Leave this mission?", () => { }, toCampaign: true),
                "Leave the mission and go back to the campaign. A mission left unfinished is not recorded - it is played again next time.");
        else
            Big("Main menu", () => Leave("Leave this game?", () => { }), "Leave this game and go back to the main menu.");
        Big("Quit game", () => Leave("Quit the game?", App.I.Quit), "Close the game.").AddThemeColorOverride("font_color", Palette.WoundsRed);

        var panel = HudKit.Panel(new ChamferBox
        {
            Fill = HudKit.Glass with { A = 0.97f }, Solid = true, Border = HudKit.Lime, Cut = 14, Glow = HudKit.Lime with { A = 0.3f },
            ContentMarginLeft = 30, ContentMarginRight = 30, ContentMarginTop = 22, ContentMarginBottom = 26,
        }, v);
        veil.AddChild(panel);
        panel.SetAnchorsPreset(LayoutPreset.Center);
        panel.GrowHorizontal = GrowDirection.Both;
        panel.GrowVertical = GrowDirection.Both;
        _hud.AddChild(veil);
        _menu = veil;
    }

    private void CloseMenu()
    {
        if (_menu != null && IsInstanceValid(_menu)) _menu.QueueFree();
        _menu = null;
    }

    /// <summary>Leaving the game: asks first (unsaved progress is lost), then goes to the main menu and does <paramref name="then"/>.</summary>
    private void Leave(string question, Action then, bool toCampaign = false, bool toHowToPlay = false)
    {
        bool saved = _lastSaveRound == Session.Table.Progress.RoundCount && Session.Table.Progress.RoundCount != null;
        Confirm(question, toHowToPlay ? "The practice battle ends. Lessons you finished are saved." : Session.EndedText != null || saved ? "This game ends." : "This game ends - anything since your last save is lost.",
            "Leave", () => { if (toHowToPlay) App.I.BackTo<HowTo.HowToPlayScreen>(); else if (toCampaign) ToCampaign(); else App.I.ToMainMenu(); then(); }, "Stay");
    }

    private int? _lastSaveRound;

    private string SuggestedSaveName()
    {
        var p = Session.Table.Progress;
        string game = FDG.GameSystemInfo.DisplayName(Session.Lobby.Vm.GameSystem);   // p.GameSystem says Grimdark Future before round 1
        string round = p.RoundCount is int r ? $"Round {r}" : "Set-up";
        string them = string.Join(" vs ", Session.Seats.Select(x => x.Faction.Length > 0 ? x.Faction : x.Name));
        return $"{game} - {them} - {round} - {DateTime.Now:yyyy-MM-dd HH-mm}";
    }

    private void SaveNow(string name)
    {
        if (!Session.Lobby.Vm.HasHostPrivileges) { Toast("Only the host can save the game."); return; }
        if (Session.Table.Progress.RoundCount == null) { Toast("Saving opens once round 1 starts."); return; }
        string? path = Session.Lobby.SaveGame(name, out string error);
        if (path == null) { Toast(error); return; }
        _lastSaveRound = Session.Table.Progress.RoundCount;
        Toast($"Saved: {System.IO.Path.GetFileNameWithoutExtension(path)}");
        CloseMenu();
    }

    // ================================================================== game over

    private void Rematch()
    {
        if (FdgRaylib.Lobby.LobbySession.LastLaunch is not { } plan) return;
        App.I.ToMainMenu();
        // The old lobby lets go of the network port as it leaves the tree; host the new one a moment later.
        App.I.Later(() =>
        {
            if (FdgRaylib.Lobby.LobbySession.TryHost(plan.System, plan.Mode, out var lobby, out string error) && lobby != null)
            {
                lobby.ApplyRematch(plan);
                App.I.Open<LobbyScreen>(Scenes.Lobby, l => l.Session = lobby);
            }
            else App.I.Message("Can't start the rematch", error);
        });
    }

    private void SaveReport()
    {
        var p = Session.Table.Progress;
        var scores = p.Scores;
        var lines = Session.Seats.Select(seat => $"{seat.Name}{(seat.Faction.Length > 0 ? $" ({seat.Faction})" : "")}: {scores.FirstOrDefault(x => x.PlayerID.Equals(seat.Id)).ObjectiveCount} objectives");
        try
        {
            string text = Session.Report.ExportText($"{FDG.GameSystemInfo.DisplayName(p.GameSystem)} - {FDG.GameSystemInfo.ModeLabel(p.GameMode, p.GameSystem)}",
                Session.EndedText ?? "", lines);
            string path = System.IO.Path.Combine(FdgRaylib.SaveLoad.SavePaths.FolderPath, $"Battle Report {DateTime.Now:yyyy-MM-dd HH-mm-ss}.txt");
            System.IO.File.WriteAllText(path, text);
            Toast($"Battle report saved in Saved Games: {System.IO.Path.GetFileName(path)}");
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Toast("Couldn't write the battle report: " + ex.Message);
        }
    }

    /// <summary>#187: where the recovery save went when a dropped connection ended the game (host only).</summary>
    private void AddRecoveryNote(VBoxContainer v)
    {
        if (Session.RecoveryNote is not { } note) return;
        v.AddChild(Forge.ForgeWidgets.Wrapped(note, 16, HudKit.Gold));
    }

    private void ShowGameOver()
    {
        GD.Print($"Game over: {Session.EndedText}");
        if (Session.Campaign is { } campaign) { ShowCampaignOver(campaign); return; }
        if (Session.ArmyCampaign is { } armyCampaign) { ShowArmyCampaignOver(armyCampaign); return; }
        var v = new VBoxContainer();
        v.AddThemeConstantOverride("separation", 12);
        v.AddChild(HudKit.Text("GAME OVER", 48, HudKit.Lime, HudKit.Exo(800), HorizontalAlignment.Center));
        v.AddChild(HudKit.Text(Session.EndedText ?? "", 24, HudKit.Fg, HudKit.Semi, HorizontalAlignment.Center));
        AddRecoveryNote(v);
        // Kai, 2026-11-11: the score on the Game Over card - objectives held (what decides the game), and what is left.
        var grid = new GridContainer { Columns = 4, SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
        grid.AddThemeConstantOverride("h_separation", 28);
        grid.AddThemeConstantOverride("v_separation", 4);
        // A mission card game is decided on victory points, so that is the first column there (Kai, 2026-11-19).
        Dictionary<PlayerID, int>? vp = VictoryPoints();
        foreach (string h in new[] { "", vp != null ? "VICTORY POINTS" : "OBJECTIVES", "UNITS LEFT", "POINTS LEFT" })
            grid.AddChild(HudKit.Text(h, 12, HudKit.Dim, HudKit.Tracked(HudKit.Bold, 2), HorizontalAlignment.Center));
        var scores = Session.Table.Progress.Scores;
        foreach (GameSession.Seat seat in Session.Seats)
        {
            var units = Session.Table.Units.Objects.Where(u => u.PlayerID.Equals(seat.Id) && u.Models.Any(m => m.GetIsAlive())).ToList();
            int obj = vp != null ? vp.GetValueOrDefault(seat.Id) : scores.FirstOrDefault(x => x.PlayerID.Equals(seat.Id)).ObjectiveCount;
            grid.AddChild(HudKit.Text(seat.Name, 20, _table.SeatColour(seat.Id), HudKit.Bold));
            grid.AddChild(HudKit.Text(obj.ToString(), 26, HudKit.Fg, HudKit.Exo(800), HorizontalAlignment.Center));
            grid.AddChild(HudKit.Text(units.Count.ToString(), 20, HudKit.Fg, HudKit.Semi, HorizontalAlignment.Center));
            grid.AddChild(HudKit.Text(units.Sum(u => u is UnitData ud ? ud.PointCost : 0).ToString(), 20, HudKit.Fg, HudKit.Semi, HorizontalAlignment.Center));
        }
        v.AddChild(grid);
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 12);
        string? noRematch = FdgRaylib.Lobby.LobbySession.RematchUnavailableReason(Session.Lobby);
        var rematch = Ui.Button("Rematch", Rematch, noRematch ?? "Same game, same seats, same armies - back to the lobby to LAUNCH again.", "CommitButton");
        rematch.Disabled = noRematch != null;
        rematch.Name = "Rematch";
        var report = Ui.Button("Save battle report", SaveReport, "Write everything that happened (with the dice) to a text file in the Saved Games folder.");
        report.Name = "SaveReport";
        var look = Ui.Button("Look at the table", () => { _gameOver?.Hide(); }, "Close this card and look round the final table. The Results button at the top right brings it back.");
        var menu = Ui.Button("Main menu", App.I.ToMainMenu, "Back to the main menu.", "BackButton");
        row.AddChild(rematch);
        row.AddChild(report);
        row.AddChild(ReplayButton());
        row.AddChild(look);
        row.AddChild(menu);
        v.AddChild(row);
        _gameOver = HudKit.Panel(new ChamferBox { Fill = HudKit.Glass with { A = 0.96f }, Border = HudKit.Lime, Cut = 16, Glow = HudKit.Lime with { A = 0.35f }, ContentMarginLeft = 40, ContentMarginRight = 40, ContentMarginTop = 28, ContentMarginBottom = 28 }, v);
        HudKit.Place(_hud, _gameOver, LayoutPreset.Center);
    }

    /// <summary>
    /// The end of a Quest campaign mission (Quest Campaigns mockup F, approved 2026-11-12): complete or failed, the
    /// objectives, the rewards, what happened to each hero (knock-outs and the injury rolled; the book's 3 wounds and
    /// 3 power back), new skills waiting to be picked, and Continue to campaign. Read from the campaign's own record,
    /// written when the game ended.
    /// </summary>
    private void ShowCampaignOver(FdgRaylib.Quest.QuestCampaignLaunch launch)
    {
        FDG.EGameSystem system = launch.System;
        var found = FdgRaylib.Quest.CampaignPaths.Find(FdgRaylib.Quest.QuestGameTypes.For(system), launch.CampaignName);
        var last = found is { } f ? FdgRaylib.Quest.QuestCampaignSession.LastRecord(f.Campaign) : null;
        FDG.Quest.CampaignMissionRecord? record = last?.Record;
        bool won = record?.Outcome == "success";

        var v = new VBoxContainer { CustomMinimumSize = new Vector2(640, 0) };
        v.AddThemeConstantOverride("separation", 10);
        v.AddChild(HudKit.Text(record == null ? "GAME OVER" : won ? "MISSION COMPLETE" : "MISSION FAILED", 44, record == null || won ? HudKit.Lime : Palette.WoundsRed, HudKit.Exo(800), HorizontalAlignment.Center));
        v.AddChild(HudKit.Text($"{launch.Title} - {FdgRaylib.Quest.QuestJournal.DifficultyName(launch.Difficulty)}" + (record != null ? $" - {record.Rounds} rounds" : ""), 18, HudKit.Dim, HudKit.Semi, HorizontalAlignment.Center));
        AddRecoveryNote(v);
        if (record == null)
        {
            v.AddChild(Forge.ForgeWidgets.Wrapped((Session.EndedText ?? "") + "\nThe result could not be recorded on this computer (the heroes' files are on the host's).", 16, HudKit.Fg));
        }
        else
        {
            var lines = FdgRaylib.Quest.QuestJournal.RecordLines(record, system);
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 3);
            foreach (string line in lines) box.AddChild(Forge.ForgeWidgets.Wrapped(line, 16, HudKit.Fg));
            v.AddChild(HudKit.Panel(new ChamferBox { Fill = HudKit.Well, Border = HudKit.Edge, Cut = 8 }, HudKit.Pad(box, 14, 10, 14, 10)));
            v.AddChild(Forge.ForgeWidgets.Wrapped(won
                ? "Book: after a mission the heroes restore 3 wounds and 3 power; status conditions and injuries stay."
                : "Book: every hero fell, so they all count as killed and suffer injuries, and the chapter starts again from its first mission.", 14, HudKit.Dim));
            if (found is { } fc)
            {
                var waiting = FdgRaylib.Quest.QuestCampaignSession.Party(fc.Campaign)
                    .Where(p => p.Hero != null && p.Hero.SkillSlots > p.Hero.Skills.Count).Select(p => p.Hero!.Name).ToList();
                if (waiting.Count > 0)
                    v.AddChild(Forge.ForgeWidgets.Wrapped($"{string.Join(", ", waiting)} {(waiting.Count == 1 ? "has" : "have")} a new skill to pick - in the Hero Builder (Edit).", 16, Palette.HeroGold));
            }
        }
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 12);
        var look = Ui.Button("Look at the table", () => { _gameOver?.Hide(); }, "Close this card and look round the final table. The Results button at the top right brings it back.");
        var report = Ui.Button("Save battle report", SaveReport, "Write everything that happened (with the dice) to a text file in the Saved Games folder.");
        report.Name = "SaveReport";
        var cont = Ui.Button("CONTINUE TO CAMPAIGN", App.I.BackTo<Quest.QuestCampaignsScreen>, "Back to the campaign, with this mission recorded.", "CommitButton");
        cont.Name = "ContinueCampaign";
        cont.CustomMinimumSize = new Vector2(260, 52);
        row.AddChild(look);
        row.AddChild(report);
        row.AddChild(ReplayButton());
        row.AddChild(cont);
        v.AddChild(row);
        _gameOver = HudKit.Panel(new ChamferBox { Fill = HudKit.Glass with { A = 0.96f }, Border = record == null || won ? HudKit.Lime : Palette.WoundsRed, Cut = 16, ContentMarginLeft = 36, ContentMarginRight = 36, ContentMarginTop = 24, ContentMarginBottom = 24 }, v);
        HudKit.Place(_hud, _gameOver, LayoutPreset.Center);
    }

    /// <summary>Back to whichever campaign screen this mission came from.</summary>
    private void ToCampaign()
    {
        if (Session.ArmyCampaign != null) App.I.BackTo<Campaign.ArmyCampaignsScreen>();
        else App.I.BackTo<Quest.QuestCampaignsScreen>();
    }

    /// <summary>
    /// The end of an army campaign mission (Army Campaign mockup F, approved 2026-11-12): the result, the campaign score,
    /// what the game wrote into the journal (casualty rolls, XP, treasury), the choices now waiting, and CONTINUE TO CAMP.
    /// Read from the campaign files, written by the host the moment the game was decided.
    /// </summary>
    private void ShowArmyCampaignOver(FdgRaylib.Quest.ArmyCampaignLaunch launch)
    {
        var r = FdgRaylib.Quest.MissionSetupSession.AfterMission(launch.CampaignPath);
        var v = new VBoxContainer { CustomMinimumSize = new Vector2(680, 0) };
        v.AddThemeConstantOverride("separation", 10);
        v.AddChild(HudKit.Text(r == null ? "GAME OVER" : (r.Won ? "VICTORY" : "DEFEAT") + $" - MISSION {r.Info.Matches}", 44, r == null || r.Won ? HudKit.Lime : Palette.WoundsRed, HudKit.Exo(800), HorizontalAlignment.Center));
        AddRecoveryNote(v);
        if (r == null)
            v.AddChild(Forge.ForgeWidgets.Wrapped((Session.EndedText ?? "") + "\nThe result could not be recorded on this computer.", 16, HudKit.Fg));
        else
        {
            string score = r.Standing.HasTarget ? $"you are now {r.Standing.YourVp} VP of {r.Standing.VpTarget}, the rival {r.Standing.RivalVp}" : $"you {r.Standing.YourVp} VP, the rival {r.Standing.RivalVp}";
            v.AddChild(HudKit.Text($"{r.Info.Name} vs {r.Rival?.Name ?? "a one-off opponent"} - {score}", 18, HudKit.Dim, HudKit.Semi, HorizontalAlignment.Center));
            if (r.Standing.IsOver)
                v.AddChild(HudKit.Text(r.Standing.Outcome switch { FDG.Campaign.ECampaignOutcome.YouWon => "YOU WON THE CAMPAIGN!", FDG.Campaign.ECampaignOutcome.RivalWon => "THE RIVAL WON THE CAMPAIGN", _ => "THE CAMPAIGN IS A DRAW" },
                    24, r.Standing.Outcome == FDG.Campaign.ECampaignOutcome.YouWon ? Palette.HeroGold : Palette.WoundsRed, HudKit.Bold, HorizontalAlignment.Center));
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 3);
            foreach (string line in r.Record) box.AddChild(Forge.ForgeWidgets.Wrapped(line, 15, HudKit.Fg));
            if (Session.CampaignNote is { Length: > 0 } note)
                foreach (string line in note.Split('\n')) box.AddChild(Forge.ForgeWidgets.Wrapped(line, 14, HudKit.Dim));
            var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 260), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            scroll.AddChild(box);
            v.AddChild(HudKit.Panel(new ChamferBox { Fill = HudKit.Well, Border = HudKit.Edge, Cut = 8 }, HudKit.Pad(scroll, 14, 10, 14, 10)));
            int waiting = r.Waiting + r.RivalWaiting;
            if (waiting > 0)
                v.AddChild(Forge.ForgeWidgets.Wrapped($"{waiting} choice{(waiting == 1 ? " is" : "s are")} waiting in the Camp" + (r.RivalWaiting > 0 ? $" ({r.RivalWaiting} in the rival's army - you do its books)." : "."), 16, Palette.HeroGold));
        }
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        row.AddThemeConstantOverride("separation", 12);
        row.AddChild(Ui.Button("Look at the table", () => { _gameOver?.Hide(); }, "Close this card and look round the final table. The Results button at the top right brings it back."));
        row.AddChild(Ui.Button("Save battle report", SaveReport, "Write everything that happened (with the dice) to a text file in the Saved Games folder.").Also(x => x.Name = "SaveReport"));
        row.AddChild(ReplayButton());
        // #467: a map campaign's battle goes back to the map, which records it and carries the turn on.
        bool onMap = FdgRaylib.Quest.MapCampaignSession.IsMapCampaign(r?.Info);
        var cont = onMap
            ? Ui.Button("CONTINUE TO THE MAP", App.I.BackTo<Campaign.MapCampaignScreen>, "Back to the campaign map: this battle is recorded there and the turn carries on.", "CommitButton")
            : Ui.Button("CONTINUE TO CAMP", App.I.BackTo<Campaign.ArmyCampaignsScreen>, "Back to the Camp, with this mission recorded.", "CommitButton");
        cont.Name = "ContinueCampaign";
        cont.CustomMinimumSize = new Vector2(260, 52);
        row.AddChild(cont);
        v.AddChild(row);
        _gameOver = HudKit.Panel(new ChamferBox { Fill = HudKit.Glass with { A = 0.96f }, Border = r == null || r.Won ? HudKit.Lime : Palette.WoundsRed, Cut = 16, ContentMarginLeft = 36, ContentMarginRight = 36, ContentMarginTop = 24, ContentMarginBottom = 24 }, v);
        HudKit.Place(_hud, _gameOver, LayoutPreset.Center);
    }
}
