using Godot;
using GInput = Godot.Input;

namespace OprGodot.Pads;

/// <summary>A screen whose camera the right stick drives in pointer mode (the battle).</summary>
public interface IPadCamera
{
    /// <summary><paramref name="look"/> turns (x) and tilts (y) the camera, <paramref name="pan"/> slides it
    /// (y up = forward, like W), both -1..1, for <paramref name="dt"/> seconds.</summary>
    void PadCamera(Vector2 look, Vector2 pan, double dt);
    /// <summary>LT held + right stick up / down: zoom (-1..1, negative = in).</summary>
    void PadZoom(float rate, double dt) { }
}

/// <summary>One action on the controller's action wheel (Kai, 2026-11-28, decision 7).</summary>
/// <param name="Why">The hover text: what it does, or why it can't be picked.</param>
public sealed record PadWheelItem(string Label, string Icon, bool Enabled, string? Why, bool Dim, Action Choose);

/// <summary>A screen that can put the unit being deployed down on its own (the battle, decision 9).</summary>
public interface IPadAutoPlace
{
    bool PadCanAutoPlace { get; }
    void PadAutoPlace();
}

/// <summary>A screen with an action wheel on RT (the battle).</summary>
public interface IPadWheel
{
    /// <summary>The actions to show now and where to centre the wheel (the picked unit), or null with why not.</summary>
    IReadOnlyList<PadWheelItem>? PadWheel(Vector2 pointer, out Vector2 centre, out string? why);
}

/// <summary>A screen whose pointer can jump between units, XCOM-style (the battle). Each returns where the pointer
/// should go on screen, or null for nowhere.</summary>
public interface IPadTargets
{
    /// <summary>LB / RB: the previous / next unit the open decision can pick (else the next enemy).</summary>
    Vector2? PadCycle(int dir);
    /// <summary>Y: select the next ready unit of yours.</summary>
    Vector2? PadNextUnit();
    /// <summary>Stick let go here: the centre of a pickable unit under it, to settle on.</summary>
    Vector2? PadSnap(Vector2 at);
    /// <summary>The pointer is over a pickable unit (it slows down there).</summary>
    bool PadOverTarget(Vector2 at);
    /// <summary>Where the units the open decision can pick are on screen - the cursor's aim assist pulls onto them.</summary>
    IEnumerable<Rect2> PadTargetRects() => Array.Empty<Rect2>();
}

/// <summary>A screen that takes the battle keys a controller presses straight from the driver, instead of as key
/// presses - which a highlighted button would catch first (Space presses a focused button).</summary>
public interface IPadKeys
{
    void PadKey(Key key);
}

/// <summary>A screen played by several people at one computer (a two-player battle): each controller plays one seat.</summary>
public interface IPadSeats
{
    /// <summary>How many seats are played at this computer (0 or 1 = no split).</summary>
    int PadSeatCount { get; }
    /// <summary>The seat whose decision is open now (0-based), or null when no one's is (bots acting, between turns).</summary>
    int? PadSeat { get; }
    string PadSeatName(int seat);
}

/// <summary>A screen made of separate panels the menu highlight jumps between with LB / RB (the battle, Kai 2026-11-25).
/// In order; ones hidden or with nothing to highlight are skipped.</summary>
public interface IPadPanels
{
    IReadOnlyList<(string Name, Control Panel)> PadPanels { get; }
}

/// <summary>A screen that wants the controller pointer from the start rather than the menu highlight.</summary>
public interface IPadPointerScreen { }

/// <summary>
/// Xbox / PlayStation controller support (Kai, 2026-11-24, for couch play). One node under App that turns pad input
/// into what the game already understands, so no screen needs its own controller code:
/// <list type="bullet">
/// <item><b>Menu mode</b> - the d-pad / left stick move a highlight between buttons and A presses it (Godot's own focus
/// handling); B is Back. Buttons screens made mouse-only are opened up to the highlight while the pad is in use.
/// LB / RB change tabs, Y held shows the highlighted thing's hover text, the right stick and triggers scroll.</item>
/// <item><b>Pointer mode</b> - the left stick moves a pointer that is the mouse: A is the left button (hold to drag), B
/// the right, the triggers the wheel. Hover cards and tooltips work as they do with a mouse. The battle, map editor,
/// Asset Lab and campaign map start in it; the left stick click swaps modes anywhere.</item>
/// <item><b>Battle</b> - on top of the pointer: the right stick turns and tilts the camera, the pointer at a screen
/// edge pans it, and the face buttons / d-pad press the battle's own keys (<see cref="Pad.All"/>).</item>
/// </list>
/// The layout itself is data in <see cref="Pad"/>; this only carries it out.
/// </summary>
public partial class PadDriver : Node
{
    public static PadDriver? I { get; private set; }

    /// <summary>The last pad that did anything (-1 = none yet) - decides Xbox or PlayStation pictures.</summary>
    public static int LastDevice { get; private set; } = -1;

    /// <summary>True while the pad is what the player is using (the last input came from it), false after the mouse
    /// or keyboard is used. The highlight, pointer ring and hints only show while true.</summary>
    public static bool Active { get; private set; }

    /// <summary>Marks the mouse and key events this node makes, so they don't count as the player using the mouse.</summary>
    private const int Synth = 9001;

    private PadOverlay _overlay = null!;
    private ActionWheel _wheel = null!;
    private bool _zoomHeld;
    private double _wheelSliceAge = 99;
    private int _wheelLastSlice = -1;

    /// <summary>The action wheel is open (RT held in a battle).</summary>
    public bool WheelOpen => _wheel.IsOpen;
    /// <summary>LT is held in a battle (the right stick zooms).</summary>
    public bool ZoomHeld => _zoomHeld;
    private Control? _lastTop;
    private bool? _pointerOverride;
    private Vector2 _ptr;
    private bool _ptrPlaced;
    private MouseButtonMask _mask;
    private bool _lt, _rt;
    private int _scrollHeld;
    private double _wheelAcc, _unlockTimer;
    private readonly List<(WeakRef Ref, Control.FocusModeEnum Was)> _unlocked = new();

    /// <summary>D-pad directions held in the battle: the camera slides that way.</summary>
    private readonly HashSet<Vector2> _camHeld = new();

    /// <summary>Y is held in menu mode: show the highlighted thing's hover text.</summary>
    public bool InfoHeld { get; private set; }

    /// <summary>Pointer mode on the screen showing (the screen's default unless the left stick click swapped it).</summary>
    public bool PointerMode => _pointerOverride ?? DefaultPointer(App.I.TopScreen);

    public bool InBattle => App.I.TopScreen is Battle.BattleScreen;

    /// <summary>The pointer, in the game's 1920x1080-ish canvas coordinates.</summary>
    public Vector2 Pointer => _ptr;

    public override void _EnterTree() => I = this;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        Pad.InstallMenuActions();
        var layer = new CanvasLayer { Layer = 120 };
        AddChild(layer);
        AddChild(new InputPrompts { Name = "InputPrompts" });
        _wheel = new ActionWheel();
        layer.AddChild(_wheel);
        _overlay = new PadOverlay();
        layer.AddChild(_overlay);
        GInput.JoyConnectionChanged += OnJoyConnection;
        GetTree().NodeAdded += n => { if (n is Window w && w != GetTree().Root) _windows.Add(WeakRef(w)!); };
        GetViewport().GuiFocusChanged += OnFocusChanged;
        foreach (int d in GInput.GetConnectedJoypads()) GD.Print($"Controller: {GInput.GetJoyName(d)} (device {d}).");
    }

    private void OnJoyConnection(long device, bool connected)
    {
        string name = GInput.GetJoyName((int)device);
        GD.Print($"Controller {(connected ? "connected" : "disconnected")}: {name} (device {device}).");
        if (!Pad.Prefs.Enabled) return;
        if (connected) LastDevice = (int)device;
        _overlay.Toast(connected
            ? $"Controller connected: {(Pad.IsPlayStation((int)device) ? "PlayStation" : "Xbox")} ({name})"
            : "Controller disconnected.");
        if (!connected && GInput.GetConnectedJoypads().Count == 0) SetActive(false);
    }

    /// <summary>The highlight moved: the (hidden) mouse goes with it, so everything a screen shows on hover - the Army
    /// Forge's unit preview, tooltips - shows for the highlighted thing too.</summary>
    private void OnFocusChanged(Control c)
    {
        if (!Active || PointerMode || InfoHeld || !c.IsVisibleInTree()) return;
        HoverAt(PadOverlay.RootRect(c).GetCenter());
    }

    /// <summary>Where this node last put the system mouse (canvas coordinates) - the last few, as the OS can report
    /// them a frame or two late.</summary>
    private readonly Queue<Vector2> _warpedTo = new();

    private void Warp(Vector2 at)
    {
        _warpedTo.Enqueue(at);
        while (_warpedTo.Count > 12) _warpedTo.Dequeue();
        GetViewport().WarpMouse(at);
    }

    private void HoverAt(Vector2 at)
    {
        Warp(at);
        Vector2 w = ToWindow(at);
        GInput.ParseInputEvent(new InputEventMouseMotion { Position = w, GlobalPosition = w, Relative = Vector2.Zero, Device = Synth });
    }

    /// <summary>The system mouse arrow hides while the pad drives the menu highlight (it would sit on the highlighted
    /// button), and shows otherwise.</summary>
    private void UpdateCursor()
    {
        // Kai, 2026-11-24: no system arrow while the controller is in use, in either mode - the game draws its own cursor.
        var want = Active ? GInput.MouseModeEnum.Hidden : GInput.MouseModeEnum.Visible;
        if (GInput.MouseMode is GInput.MouseModeEnum.Visible or GInput.MouseModeEnum.Hidden && GInput.MouseMode != want) GInput.MouseMode = want;
    }

    // ================================================================== one controller per player

    /// <summary>The connected pads in seat order: first connected plays seat 1 (Settings can swap the first two).</summary>
    /// <summary>Test driver only: pretend these pads are connected (the cloud has none).</summary>
    public static List<int>? TestPads { get; set; }

    private static List<int> PadsInSeatOrder()
    {
        var pads = (TestPads ?? GInput.GetConnectedJoypads().ToList()).OrderBy(d => d).ToList();
        if (Pad.Prefs.SwapPlayers && pads.Count >= 2) (pads[0], pads[1]) = (pads[1], pads[0]);
        return pads;
    }

    /// <summary>Which pad may play now: in a two-player battle with a pad per seat, the pad of the seat whose turn it
    /// is; otherwise any (null).</summary>
    public int? TurnDevice()
    {
        if (App.I.TopScreen is not IPadSeats seats || seats.PadSeatCount < 2) return null;
        var pads = PadsInSeatOrder();
        if (pads.Count < seats.PadSeatCount) return null; // not a pad each: share
        return seats.PadSeat is { } seat ? pads[seat] : null;
    }

    /// <summary>Whose turn it is, for the hint strip ("Kai's turn"), when the pads are split by player.</summary>
    public string? TurnName()
    {
        if (TurnDevice() == null || App.I.TopScreen is not IPadSeats seats || seats.PadSeat is not { } seat) return null;
        return seats.PadSeatName(seat);
    }

    private double _wrongPadToastIn;
    private Control? _seatsAnnounced;

    /// <summary>The first time a split two-player battle shows, say which controller is whose.</summary>
    private void AnnounceSeats(Control? top)
    {
        if (top == _seatsAnnounced || top is not IPadSeats seats || seats.PadSeatCount < 2) return;
        if (PadsInSeatOrder().Count < seats.PadSeatCount) return;
        _seatsAnnounced = top;
        _overlay.Toast(string.Join("   ", Enumerable.Range(0, seats.PadSeatCount).Select(i => $"Controller {i + 1}: {seats.PadSeatName(i)}"))
                       + "   (Settings -> Controls -> Swap players)");
    }

    /// <summary>Kai, 2026-11-24: "we're going to focus on cursor mode ... it feels like Destiny's menus". Every
    /// screen starts with the cursor; the left stick click still swaps to the menu highlight.</summary>
    private static bool DefaultPointer(Control? top) => true;

    /// <summary>Screens where B stays a right click (the battle, the editors - right click does something there).
    /// Everywhere else B goes back a page, like Esc.</summary>
    private static bool RightClickScreen(Control? top) => top is Battle.BattleScreen or IPadPointerScreen
        or Maps.MapEditorScreen or Lab.AssetLabScreen or Lab.TerrainWorkshopScreen or Campaign.MapCampaignScreen
        or Maps.MatchTerrainScreen or Lab.FacingReviewScreen;

    // ================================================================== input

    public override void _Input(InputEvent e)
    {
        bool pad = e is InputEventJoypadButton or InputEventJoypadMotion;
        if (!Pad.Prefs.Enabled)
        {
            if (pad) GetViewport().SetInputAsHandled();
            return;
        }
        if (!pad)
        {
            // The player went back to the mouse or keyboard: hide the pad's marks and put the menus back as they were.
            // Moving the system mouse ourselves (WarpMouse) makes the OS report a motion too: that one lands where we
            // put it and is not the player.
            if (e is InputEventMouseMotion own && _warpedTo.Any(w => own.Position.DistanceTo(w) < 3)) return;
            if (e.Device != Synth && (e is InputEventKey { Pressed: true } or InputEventMouseButton { Pressed: true }
                                      || (e is InputEventMouseMotion m && m.Relative.LengthSquared() > 9)))
                SetActive(false);
            return;
        }
        Hud.UiJuice.NoteInput(e);
        Hud.ScrollKeeper.NoteIntent();

        // Two players at one computer: only the controller of the player whose turn it is plays. Start (the pause
        // menu) works for both.
        if (TurnDevice() is { } turnPad && e.Device != turnPad
            && !(e is InputEventJoypadButton { ButtonIndex: JoyButton.Start }))
        {
            if (e is InputEventJoypadButton { Pressed: true } && _wrongPadToastIn <= 0 && TurnName() is { } who)
            {
                _overlay.Toast($"It's {who}'s turn - their controller plays.");
                _wrongPadToastIn = 2.5;
            }
            GetViewport().SetInputAsHandled();
            return;
        }

        if (e is InputEventJoypadMotion jm)
        {
            if (Math.Abs(jm.AxisValue) > Pad.Prefs.Deadzone) { LastDevice = jm.Device; SetActive(true); }
            if (jm.Axis is JoyAxis.TriggerLeft or JoyAxis.TriggerRight) { Trigger(jm.Axis == JoyAxis.TriggerLeft, jm.AxisValue); GetViewport().SetInputAsHandled(); return; }
            // Sticks are read each frame in _Process (the left one moves the highlight or the pointer).
            GetViewport().SetInputAsHandled();
            return;
        }

        var jb = (InputEventJoypadButton)e;
        LastDevice = jb.Device;
        SetActive(true);
        if (Pad.FromJoy(jb.ButtonIndex) is not { } button) { GetViewport().SetInputAsHandled(); return; }
        if (Button(button, jb.Pressed)) GetViewport().SetInputAsHandled();
    }

    /// <summary>The triggers are axes; past half-way they count as pressed.</summary>
    private void Trigger(bool left, float value)
    {
        ref bool held = ref (left ? ref _lt : ref _rt);
        bool now = held ? value > 0.3f : value > 0.5f;
        if (now == held) return;
        held = now;
        Button(left ? PadButton.LT : PadButton.RT, now);
    }

    /// <summary>One button going down or up. True = handled here (Godot's menus don't see it).</summary>
    private bool Button(PadButton b, bool pressed)
    {
        // The action wheel open: B cancels it, the trigger letting go picks; nothing else acts underneath.
        if (_wheel.IsOpen && Pad.Find(b, true, true) is not { Act: PadDo.ActionWheel })
        {
            if (pressed && b == PadButton.B) CloseWheel(pick: false);
            return true;
        }
        // Chords in a battle (Pad.cs "bat.mission" etc.): View held + a face button. View alone, tapped, is the report -
        // sent when it comes back up with no chord made, so holding it never opens the report as well.
        if (InBattle && b == PadButton.Back)
        {
            if (pressed) { Pad.Holding = PadButton.Back; _chordMade = false; }
            else
            {
                bool tap = Pad.Holding == PadButton.Back && !_chordMade;
                Pad.Holding = null;
                if (tap && Pad.Find(PadButton.Back, true, true) is { } report) { Do(report, true); Do(report, false); }
            }
            return true;
        }
        if (InBattle && Pad.Holding != null && Pad.Chord(b, true) is { } chord)
        {
            if (pressed) _chordMade = true;
            Do(chord, pressed);
            return true;
        }
        if (!InBattle) Pad.Holding = null;
        if (!PointerMode)
        {
            // The first press with nothing highlighted only puts the highlight on the screen.
            if (pressed && b == PadButton.A && NeedsFocus())
            {
                FocusDefault();
                return true;
            }
            // The d-pad moves the highlight here rather than through Godot, so it stays inside a popup that is open
            // (Godot's own search would wander to buttons behind it) and leaves a text box like any other row.
            if (Dir(b) is { } dir)
            {
                if (pressed) { Navigate(dir); _repeatDir = dir; _repeatIn = 0.38; }
                else if (_repeatDir == dir) _repeatDir = null;
                return true;
            }
            // A battle in menu-highlight mode keeps the battle's own buttons that don't clash with moving the highlight
            // (Kai, 2026-11-24: "work on controller mode more ... especially in game"): X confirms, Y picks the next
            // ready unit, Start is the menu, View the report, the right stick click the top view.
            if (InBattle && (b is PadButton.X or PadButton.Y or PadButton.Start or PadButton.Back or PadButton.RStick
                    || Pad.Find(b, true, true) is { Act: PadDo.ActionWheel or PadDo.ZoomHold })
                && Pad.Find(b, true, true) is { } battleBind)
            {
                Do(battleBind, pressed);
                return true;
            }
            // A on a text box: the on-screen keyboard (lane 3, 2026-11-27) - a pad has no keys to type with.
            if (b == PadButton.A && Focused() is LineEdit box && box.Editable && box.IsVisibleInTree())
            {
                if (pressed) OnScreenKeyboard.For(box);
                return true;
            }
            // A on something that only shows hover text or takes a click (a unit card rule, an army list row, a report
            // line): click it, as the mouse would.
            if (b == PadButton.A && Focused() is { } tip && tip.HasMeta(PadTip) && tip.IsVisibleInTree())
            {
                if (pressed)
                {
                    _ptr = PadOverlay.RootRect(tip).GetCenter();
                    _ptrPlaced = true;
                    Warp(_ptr);
                    Mouse(MouseButton.Left, true);
                    Mouse(MouseButton.Left, false);
                }
                return true;
            }
            // LB / RB in a battle: jump between its panels (Kai, 2026-11-25) - Actions, the unit card, the army list...
            // A popup in front (the Esc menu, a big decision) keeps LB / RB for its own tabs.
            if (b is PadButton.LB or PadButton.RB && InBattle && App.I.TopScreen is IPadPanels panels && CyclePanel(panels, b == PadButton.RB ? 1 : -1, pressed))
                return true;
            if (Pad.Find(b, false, false) is not { } bind) return false; // Godot's own: move, press, back
            Do(bind, pressed);
            return true;
        }
        // B on a menu screen: back a page (Esc), as in Destiny's menus (Kai, 2026-11-24, Table Setup first).
        if (b == PadButton.B && !RightClickScreen(App.I.TopScreen))
        {
            // The on-screen Back: each screen's own guard still runs first (an open picker closes before the page goes).
            if (pressed) { ReleaseMouse(); BackOnePage(); }
            return true;
        }
        if (Pad.Find(b, true, InBattle) is { } pb) Do(pb, pressed);
        return true; // in pointer mode nothing reaches the menus' highlight
    }

    private void KeyboardUnderPointer()
    {
        Control? under = Hovered();
        LineEdit? box = under as LineEdit ?? (under as SpinBox)?.GetLineEdit();
        if (box != null && box.Editable && Focused() == box) OnScreenKeyboard.For(box);
    }

    /// <summary>A chord was made while View was held, so letting go of View doesn't open the report.</summary>
    private bool _chordMade;

    private void Do(PadBinding bind, bool pressed)
    {
        switch (bind.Act)
        {
            case PadDo.Click:
                Mouse(MouseButton.Left, pressed);
                // A click into a text box with the pointer opens the on-screen keyboard for it.
                if (!pressed) Callable.From(KeyboardUnderPointer).CallDeferred();
                break;
            case PadDo.RightClick: Mouse(MouseButton.Right, pressed); break;
            case PadDo.Key:
                if (!PointerMode && App.I.TopScreen is IPadKeys keys) { if (pressed) keys.PadKey(bind.Key); }
                else SendKey(bind.Key, pressed);
                break;
            case PadDo.TogglePointer: if (pressed) SetPointerMode(!PointerMode); break;
            case PadDo.Info:
                InfoHeld = pressed;
                if (pressed) HoverAt(new Vector2(1, 1));
                else if (Focused() is { } f && f.IsVisibleInTree()) HoverAt(PadOverlay.RootRect(f).GetCenter());
                break;
            case PadDo.PrevTab: if (pressed) SwitchTab(-1); break;
            case PadDo.NextTab: if (pressed) SwitchTab(+1); break;
            case PadDo.PrevTarget: if (pressed && App.I.TopScreen is IPadTargets pt) GlideTo(pt.PadCycle(-1)); break;
            case PadDo.NextTarget: if (pressed && App.I.TopScreen is IPadTargets nt) GlideTo(nt.PadCycle(+1)); break;
            case PadDo.NextUnit: if (pressed && App.I.TopScreen is IPadTargets nu) GlideTo(nu.PadNextUnit()); break;
            case PadDo.CameraMove:
                if (Dir(bind.Button) is { } d) { if (pressed) _camHeld.Add(d); else _camHeld.Remove(d); }
                break;
            case PadDo.BoxSelect: Mouse(MouseButton.Left, pressed, shift: true); break;
            case PadDo.PageUp or PadDo.PageDown:
            {
                int dir = bind.Act == PadDo.PageDown ? 1 : -1;
                // Over the campaign map (a zoomable view) the triggers zoom, as before (Build 3.96).
                if (PointerMode && OverZoomSurface())
                {
                    _scrollHeld = pressed ? dir : (_scrollHeld == dir ? 0 : _scrollHeld);
                    if (pressed) _wheelAcc = 1;
                    break;
                }
                if (pressed) { PageJumpNow(dir); _pageHeld = dir; _pageIn = FdgRaylib.Controller.PageJump.RepeatAfter; }
                else if (_pageHeld == dir) _pageHeld = 0;
                break;
            }
            case PadDo.ActionWheel:
                if (pressed) OpenWheel(); else CloseWheel(pick: true);
                break;
            case PadDo.ZoomHold: _zoomHeld = pressed; break;
            case PadDo.AutoPlace: if (pressed && App.I.TopScreen is IPadAutoPlace ap) ap.PadAutoPlace(); break;
            case PadDo.ScrollUp: _scrollHeld = pressed ? -1 : (_scrollHeld == -1 ? 0 : _scrollHeld); if (pressed) _wheelAcc = 1; break;
            case PadDo.ScrollDown: _scrollHeld = pressed ? 1 : (_scrollHeld == 1 ? 0 : _scrollHeld); if (pressed) _wheelAcc = 1; break;
        }
    }

    private void SetActive(bool on)
    {
        if (Active == on) return;
        Active = on;
        UpdateCursor();
        if (!on)
        {
            InfoHeld = false;
            ReleaseMouse();
            Relock();
        }
        else if (PointerMode) PlacePointer();
    }

    /// <summary>The left stick click: swap between the menu highlight and the pointer on this screen.</summary>
    public void SetPointerMode(bool pointer)
    {
        _pointerOverride = pointer;
        if (pointer)
        {
            Vector2? at = Focused() is { } f && f.IsVisibleInTree() ? PadOverlay.RootRect(f).GetCenter() : null;
            PlacePointer(at);
            GetViewport().GuiReleaseFocus();
            _overlay.Toast("Pointer: left stick moves, A clicks. Left stick click for the menu highlight.");
        }
        else
        {
            ReleaseMouse();
            FocusDefault(near: _ptr);
            _overlay.Toast("Menu highlight: d-pad moves, A presses. Left stick click for the pointer.");
        }
    }

    // ================================================================== frame

    public override void _Process(double delta)
    {
        Control? top = App.I?.TopScreen;
        if (!PointerMode && top != null && top == _lastTop && Focused() is { } owner && top.IsAncestorOf(owner))
            _lastFocus[top] = WeakRef(owner)!;
        if (!PointerMode && top != null && top == _lastTop) KeepFocusThroughRebuilds();
        if (top != _lastTop)
        {
            // A new screen: its own default mode, and in menu mode the highlight goes on its first button.
            _lastTop = top;
            _pointerOverride = null;
            _camHeld.Clear();
            _heldName = null;
            ReleaseMouse();
            if (Active && Pad.Prefs.Enabled)
            {
                if (PointerMode) PlacePointer();
                else CallDeferred(MethodName.FocusSoon);
            }
        }
        if (!Pad.Prefs.Enabled) return;
        UpdateCursor();
        if (_wrongPadToastIn > 0) _wrongPadToastIn -= delta;
        AnnounceSeats(top);

        Vector2 left = Stick(JoyAxis.LeftX, JoyAxis.LeftY), right = Stick(JoyAxis.RightX, JoyAxis.RightY);
        if (left != Vector2.Zero || right != Vector2.Zero) SetActive(true);
        if (!Active) return;

        if (_pageHeld != 0)
        {
            _pageIn -= delta;
            if (_pageIn <= 0) { PageJumpNow(_pageHeld); _pageIn = FdgRaylib.Controller.PageJump.RepeatEvery; }
        }

        if (_wheel.IsOpen)
        {
            if (!InBattle || App.I.TopScreen is not IPadWheel) _wheel.Close();
            else
            {
                _wheel.Point(TestWheelSlice is { } ts ? RadialDir(ts) : left);
                if (_wheel.Selected >= 0) { _wheelLastSlice = _wheel.Selected; _wheelSliceAge = 0; }
                else _wheelSliceAge += delta;
                left = Vector2.Zero;
            }
        }

        // LT held in a battle: the left stick slides the camera like the d-pad (Kai, 2026-11-29), and the pointer holds still.
        Vector2 stickPan = Vector2.Zero;
        if (_zoomHeld && InBattle && top is IPadCamera) { stickPan = left; left = Vector2.Zero; }

        if (PointerMode)
        {
            MovePointer(left, delta);
            // Over something that scrolls (a list, the battle report, a card's text), the right stick scrolls it - and in
            // a battle the camera holds still meanwhile (Kai, 2026-11-24).
            bool overScroll = OverScrollable();
            if (InBattle && top is IPadCamera cam && !overScroll)
            {
                Vector2 look = new(right.X, right.Y * (Pad.Prefs.InvertCameraTilt ? -1 : 1));
                // LT held: the right stick zooms (up = in) and turns, but doesn't tilt (Kai, 2026-11-28 - zoom moved off RT).
                if (_zoomHeld) { cam.PadZoom(right.Y, delta); look.Y = 0; }
                if (_wheel.IsOpen) look = Vector2.Zero;
                Vector2 move = EdgePan();
                foreach (Vector2 d in _camHeld) move += d;
                move += stickPan;
                cam.PadCamera(look * Pad.Prefs.CameraSpeed, move.LimitLength(1f), delta);
                Wheel(_scrollHeld, delta);
            }
            // Over a zoomable view (the campaign hex map - meta "pad_zoom"), the triggers zoom like the battle's:
            // LT out, RT in (Kai, 2026-11-28: "the triggers are reversed"). Over a list they still scroll up / down.
            else Wheel((OverZoomSurface() ? -_scrollHeld : _scrollHeld) + right.Y, delta);
        }
        else
        {
            StickNavigate(left, delta);
            if (_repeatDir is { } held)
            {
                _repeatIn -= delta;
                if (_repeatIn <= 0) { Navigate(held); _repeatIn = 0.11; }
            }
            float scroll = right.Y + _scrollHeld;
            if (Math.Abs(scroll) > 0.01f) ScrollFocused(scroll * 1100f * (float)delta);
            _unlockTimer -= delta;
            if (_unlockTimer <= 0)
            {
                // Rows rebuilt since the last look (a list refilled) get opened up to the highlight too.
                _unlockTimer = 0.5;
                if (ActiveRoot() is { } root) Unlock(root);
            }
        }
    }

    private string? _heldName;
    private Vector2 _heldAt;
    private ulong _heldLostMs;

    /// <summary>A screen that rebuilds its rows when one is pressed (the Rules Guide's chapters, a list re-filled)
    /// destroys the highlighted button with them, and the next press would land on the first row. So: remember the
    /// highlighted button's name and place, and if it vanishes, put the highlight on its replacement - the button of
    /// the same name, else the nearest one to where it was - within a moment of it going.</summary>
    private void KeepFocusThroughRebuilds()
    {
        Control? f = Focused();
        if (f != null && IsInstanceValid(f) && f.IsVisibleInTree())
        {
            _heldName = f.Name;
            _heldAt = f.GetGlobalRect().GetCenter();
            _heldLostMs = 0;
            return;
        }
        if (_heldName == null || !Active) return;
        ulong now = Time.GetTicksMsec();
        if (_heldLostMs == 0) _heldLostMs = now;
        if (now - _heldLostMs > 1500) { _heldName = null; return; } // gone for good: leave it
        if (ActiveRoot() is not { } root) return;
        List<Control> all = Focusables(root).ToList();
        if (all.Count == 0) return; // the new rows aren't in yet: try next frame
        Unlock(root);
        // Same name, nearest to where it was (seat cards all have a "SeatArmy" - the one in the same card is the one).
        Control? same = _heldName.StartsWith('@') ? null : all.Where(c => c.Name == _heldName)
            .MinBy(c => c.GetGlobalRect().GetCenter().DistanceSquaredTo(_heldAt));
        Control? pick = same ?? all.Where(c => c.GetGlobalRect().GetCenter().DistanceTo(_heldAt) < 160)
            .MinBy(c => c.GetGlobalRect().GetCenter().DistanceSquaredTo(_heldAt));
        if (pick == null) return;
        pick.GrabFocus();
        EnsureVisible(pick);
    }

    /// <summary>The highlight each open screen last had, so Back lands on the button you left from.</summary>
    private readonly Dictionary<Control, WeakRef> _lastFocus = new();

    private void FocusSoon() => GetTree().CreateTimer(0.05).Timeout += () =>
    {
        foreach (Control gone in _lastFocus.Keys.Where(k => !IsInstanceValid(k)).ToList()) _lastFocus.Remove(gone);
        if (App.I.TopScreen is { } top && _lastFocus.TryGetValue(top, out WeakRef? r)
            && r.GetRef().AsGodotObject() is Control c && IsInstanceValid(c) && c.IsVisibleInTree())
        {
            c.GrabFocus();
            return;
        }
        FocusDefault();
    };

    /// <summary>Both sticks of every connected pad added up (couch play: whoever has a pad can drive), with the deadzone
    /// taken off and the rest rescaled so a light push is slow and a full push is fast.</summary>
    private Vector2 Stick(JoyAxis x, JoyAxis y)
    {
        // Test driver: "padstick:x;y;frames" holds the left stick there (the cloud has no controller).
        if (TestLeftStick is { } fake && x == JoyAxis.LeftX) return fake;
        if (TestRightStick is { } fakeR && x == JoyAxis.RightX) return fakeR;
        Vector2 v = Vector2.Zero;
        int? only = TurnDevice();
        foreach (int d in GInput.GetConnectedJoypads())
            if (only == null || d == only) v += new Vector2(GInput.GetJoyAxis(d, x), GInput.GetJoyAxis(d, y));
        float mag = Math.Min(v.Length(), 1f), dz = Math.Clamp(Pad.Prefs.Deadzone, 0.05f, 0.5f);
        if (mag <= dz) return Vector2.Zero;
        float scaled = (mag - dz) / (1 - dz);
        return v.Normalized() * scaled;
    }

    // ================================================================== pointer

    private Vector2 ViewSize => GetViewport().GetVisibleRect().Size;

    private void PlacePointer(Vector2? at = null)
    {
        _ptr = at ?? (_ptrPlaced ? _ptr : GetViewport().GetMousePosition());
        if (!_ptrPlaced && at == null && (_ptr.X <= 1 && _ptr.Y <= 1)) _ptr = ViewSize / 2;
        _ptrPlaced = true;
        SendMotion(Vector2.Zero);
    }

    private Vector2? _glide;
    private bool _stickWasMoving;

    /// <summary>Sends the pointer smoothly to a spot (a target picked with LB / RB, a unit settled on).</summary>
    private void GlideTo(Vector2? at)
    {
        if (at is not { } p) return;
        Vector2 size = ViewSize;
        _glide = new Vector2(Math.Clamp(p.X, 0, size.X - 1), Math.Clamp(p.Y, 0, size.Y - 1));
    }

    private void MovePointer(Vector2 stick, double delta)
    {
        if (stick != Vector2.Zero) { _glide = null; _stickWasMoving = true; }
        else
        {
            // Let go of the stick over something pickable: settle on its middle, so A takes it.
            if (_stickWasMoving && App.I.TopScreen is IPadTargets snap) GlideTo(snap.PadSnap(_ptr));
            _stickWasMoving = false;
            if (_glide is { } g)
            {
                Vector2 to = _ptr.DistanceTo(g) < 2 ? g : _ptr.Lerp(g, (float)Math.Min(1, delta * 16));
                if (to == g) _glide = null;
                Vector2 r = to - _ptr;
                _ptr = to;
                if (r != Vector2.Zero) SendMotion(r);
            }
            return;
        }
        // A curve: small pushes for fine aim, a full push crosses the screen in about 1.6 s.
        // Aim assist (Kai, 2026-11-28, decision 2 - Destiny-style): slower over anything clickable and a gentle pull onto
        // it, never against the stick (FdgApp Controller.AimAssist, tested there).
        float curve = Mathf.Pow(stick.Length(), 2.2f);
        var targets = AimTargets(delta);
        var at = new System.Numerics.Vector2(_ptr.X, _ptr.Y);
        float strength = Math.Clamp(Pad.Prefs.AimAssist, 0f, 1f);
        float slow = FdgRaylib.Controller.AimAssist.SpeedScale(at, targets, strength);
        float speed = 1200f * Math.Clamp(Pad.Prefs.PointerSpeed, 0.25f, 3f) * curve * slow;
        Vector2 moved = stick.Normalized() * speed * (float)delta;
        var pull = FdgRaylib.Controller.AimAssist.Pull(at, new System.Numerics.Vector2(moved.X, moved.Y), targets, strength);
        moved += new Vector2(pull.X, pull.Y);
        Vector2 size = ViewSize;
        Vector2 next = new(Math.Clamp(_ptr.X + moved.X, 0, size.X - 1), Math.Clamp(_ptr.Y + moved.Y, 0, size.Y - 1));
        Vector2 rel = next - _ptr;
        _ptr = next;
        if (rel != Vector2.Zero) SendMotion(rel);
    }

    private readonly List<FdgRaylib.Controller.AimAssist.Target> _aimTargets = new();
    private double _aimTargetsAge = 99;

    /// <summary>What the cursor's aim assist aims at: every clickable thing showing in the popup or screen in front
    /// (buttons, sliders, text boxes, each tab of a tab strip, anything with hover text), plus in a battle the units the
    /// open decision can pick. Re-read five times a second - lists scroll and rebuild under the cursor.</summary>
    private List<FdgRaylib.Controller.AimAssist.Target> AimTargets(double delta)
    {
        _aimTargetsAge += delta;
        if (_aimTargetsAge < 0.2) return _aimTargets;
        _aimTargetsAge = 0;
        _aimTargets.Clear();
        void Add(Rect2 r) => _aimTargets.Add(new(r.Position.X, r.Position.Y, r.Size.X, r.Size.Y));
        void Walk(Node n)
        {
            if (n is Control c)
            {
                if (!c.IsVisibleInTree()) return;
                if (c is TabBar bar)
                {
                    for (int i = 0; i < bar.TabCount; i++)
                        if (!bar.IsTabDisabled(i) && !bar.IsTabHidden(i))
                        {
                            Rect2 tr = bar.GetTabRect(i);
                            var tab = new Rect2(PadOverlay.RootRect(bar).Position + tr.Position, tr.Size);
                            if (PadOverlay.OnScreen(bar) is { } clip && clip.Intersects(tab)) Add(tab.Intersection(clip));
                        }
                }
                else if (c is BaseButton { Disabled: false } or Slider { Editable: true } or LineEdit { Editable: true }
                         || (c.MouseFilter != Control.MouseFilterEnum.Ignore && !string.IsNullOrEmpty(c.TooltipText) && c is not ScrollBar and not Container))
                {
                    if (PadOverlay.OnScreen(c) is { } shown) Add(shown);
                }
                if (c is TabContainer tc && tc.GetTabBar() is { } inner) Walk(inner);
            }
            foreach (Node child in n.GetChildren()) Walk(child);
        }
        if (ActiveRoot() is { } root) Walk(root);
        if (App.I.TopScreen is IPadTargets units)
            foreach (Rect2 r in units.PadTargetRects()) Add(r);
        return _aimTargets;
    }

    // ================================================================== action wheel (Kai, 2026-11-28, decision 7)

    /// <summary>Test driver: "padwheel:N" points the wheel at slice N (-1 = the middle) instead of the stick.</summary>
    public static int? TestWheelSlice { get; set; }

    private Vector2 RadialDir(int i)
    {
        if (i < 0 || _wheel.Items.Count == 0) return Vector2.Zero;
        var d = FdgRaylib.Controller.RadialMenu.Direction(i, _wheel.Items.Count);
        return new Vector2(d.X, d.Y);
    }

    private void OpenWheel()
    {
        if (App.I.TopScreen is not IPadWheel screen) return;
        Vector2 at = PointerMode ? _ptr : (Focused() is { } f && f.IsVisibleInTree() ? PadOverlay.RootRect(f).GetCenter() : ViewSize / 2);
        if (screen.PadWheel(at, out Vector2 centre, out string? why) is not { } items)
        {
            if (why != null) _overlay.Toast(why);
            return;
        }
        ReleaseMouse();
        _wheelLastSlice = -1;
        _wheelSliceAge = 99;
        _wheel.Open(items, centre);
    }

    private void CloseWheel(bool pick)
    {
        if (!_wheel.IsOpen) return;
        int slice = _wheel.Selected >= 0 ? _wheel.Selected
            : _wheelSliceAge <= FdgRaylib.Controller.RadialMenu.ReleaseGrace ? _wheelLastSlice : -1;
        var items = _wheel.Items;
        _wheel.Close();
        TestWheelSlice = null;
        if (!pick || slice < 0 || slice >= items.Count) return;
        PadWheelItem it = items[slice];
        if (!it.Enabled) { _overlay.Toast($"{it.Label}: {it.Why ?? "not available."}"); return; }
        Hud.UiSound.Click();
        // Picked on the next frame, outside the input handling (the decision may open a confirm box or a new prompt).
        Callable.From(it.Choose).CallDeferred();
    }

    // ================================================================== page jumps (Kai, 2026-11-28, decision 5)

    private int _pageHeld;
    private double _pageIn;

    /// <summary>LT / RT: a page up / down in the list under the pointer (cursor mode) or holding the highlight (menu mode),
    /// else the screen's biggest list. A list or table moves its picked row a page; a scroll box scrolls a page and the
    /// highlight goes to the row now where it was (at the end of the list: to the last row), the pointer stays put over
    /// the new rows (at the end: it goes to the last row).</summary>
    private void PageJumpNow(int dir)
    {
        Control? from = PointerMode ? Hovered() : Focused();
        ScrollContainer? sc = null;
        for (Node? n = from; n != null; n = n.GetParent())
        {
            if (n is Tree or ItemList && PageRows((Control)n, dir)) return;
            if (n is ScrollContainer s && s.IsVisibleInTree() && s.GetVScrollBar().MaxValue - s.Size.Y > 1) { sc = s; break; }
            if (n is Window) break;
        }
        if (sc == null && ActiveRoot() is { } root)
            sc = Descendants<ScrollContainer>(root).Where(s => s.IsVisibleInTree() && s.GetVScrollBar().MaxValue - s.Size.Y > 1)
                .MaxBy(s => s.Size.X * s.Size.Y);
        if (sc == null)
        {
            // No scroll box: a list or table on the screen pages its rows (the army picker's table...).
            if (ActiveRoot() is { } r2 && Descendants<Control>(r2).Where(c => c is Tree or ItemList && c.IsVisibleInTree())
                    .MaxBy(c => c.Size.X * c.Size.Y) is { } table)
                PageRows(table, dir);
            return;
        }
        ScrollBar bar = sc.GetVScrollBar();
        double before = sc.ScrollVertical, page = bar.Page > 1 ? bar.Page : sc.Size.Y, content = bar.MaxValue;
        bool atEnd = FdgRaylib.Controller.PageJump.AtEnd(before, page, content, dir);
        Vector2 keepAt = PointerMode ? _ptr : from is { } f && f.IsVisibleInTree() ? PadOverlay.RootRect(f).GetCenter() : PadOverlay.RootRect(sc).GetCenter();
        sc.ScrollVertical = (int)Math.Round(FdgRaylib.Controller.PageJump.Scroll(before, page, content, dir));
        if (OS.IsDebugBuild() && ScriptedRun.IsRequested) GD.Print($"Pad page {dir}: {sc.Name} {before} -> {sc.ScrollVertical} (page {page}, content {content}, at end {atEnd})");
        Hud.UiSound.Click();
        // Wait a frame for the rows to move, then put the highlight / pointer on the row now under the same spot.
        ScrollContainer box = sc;
        Callable.From(() =>
        {
            if (!IsInstanceValid(box)) return;
            if (PointerMode) SendMotion(Vector2.Zero); // the rows moved under the pointer: hover what is there now
            // Rows wholly in view (one cut off at the list's edge would be highlighted half out of sight). In cursor mode
            // the rows are still mouse-only, so anything clickable counts.
            bool Whole(Control c) => PadOverlay.OnScreen(c) is { } on && on.Size.Y >= c.GetGlobalRect().Size.Y * 0.9f;
            List<Control> rows = (PointerMode ? Descendants<Control>(box).Where(c => c.IsVisibleInTree() && (CanFocus(c) || Opens(c)))
                : Focusables(box)).Where(Whole).ToList();
            if (rows.Count == 0) return;
            Control land = atEnd
                ? (dir > 0 ? rows.MaxBy(c => c.GetGlobalRect().Position.Y)! : rows.MinBy(c => c.GetGlobalRect().Position.Y)!)
                : rows.MinBy(c => PadOverlay.RootRect(c).GetCenter().DistanceSquaredTo(keepAt))!;
            if (PointerMode)
            {
                if (atEnd) GlideTo(PadOverlay.RootRect(land).GetCenter());
            }
            else
            {
                Unlock(box);
                land.GrabFocus();
            }
        }).CallDeferred();
    }

    /// <summary>A page of rows in a list or table: the picked row moves about a page and is scrolled to. False when it
    /// has no rows.</summary>
    private static bool PageRows(Control c, int dir)
    {
        if (c is ItemList list && list.ItemCount > 0)
        {
            int[] sel = list.GetSelectedItems();
            float rowH = Math.Max(8f, list.GetItemRect(0).Size.Y);
            int perPage = Math.Max(1, (int)(list.Size.Y / rowH) / Math.Max(1, list.MaxColumns == 0 ? 1 : list.MaxColumns));
            int i = FdgRaylib.Controller.PageJump.Row(sel.Length == 0 ? -1 : sel[0], list.ItemCount, perPage, dir);
            while (i > 0 && i < list.ItemCount - 1 && list.IsItemDisabled(i)) i += dir;
            if (i < 0) return false;
            list.Select(i);
            list.EnsureCurrentIsVisible();
            list.EmitSignal(ItemList.SignalName.ItemSelected, i);
            Hud.UiSound.Click();
            return true;
        }
        if (c is Tree tree && FirstRow(tree) is { } first)
        {
            var rows = new List<TreeItem>();
            for (TreeItem? t = first; t != null; t = t.GetNextVisible()) if (t.IsSelectable(0)) rows.Add(t);
            if (rows.Count == 0) return false;
            float rowH = Math.Max(8f, tree.GetItemAreaRect(rows[0]).Size.Y);
            int perPage = Math.Max(1, (int)(tree.Size.Y / rowH) - 1);
            int at = tree.GetSelected() is { } s ? rows.IndexOf(s) : -1;
            int i = FdgRaylib.Controller.PageJump.Row(at, rows.Count, perPage, dir);
            rows[i].Select(0);
            tree.ScrollToItem(rows[i]);
            Hud.UiSound.Click();
            return true;
        }
        return false;
    }

    /// <summary>B on a menu screen: close what's open on top first (a popup window, the army picture grid), else go
    /// back a page.</summary>
    private void BackOnePage()
    {
        foreach (Window w in OpenWindows())
        {
            // A tooltip is a window too - not something to close with Back.
            if (w is not (AcceptDialog or PopupMenu) && !HasFocusable(w)) continue;
            if (w is AcceptDialog dialog) dialog.EmitSignal(AcceptDialog.SignalName.Canceled);
            w.Hide();
            return;
        }
        if (App.I.TopScreen is { } top && Descendants<ArmyPicker>(top).LastOrDefault(p => p.IsVisibleInTree()) is { } picker)
        {
            picker.Close();
            return;
        }
        App.I.Back();
    }

    /// <summary>The pointer (or highlight) is in a list long enough to page with LT / RT (the hint strip says so).</summary>
    public bool InLongList()
    {
        if (PointerMode) return OverScrollable();
        for (Node? n = Focused(); n is Control c; n = n.GetParent())
            if (c is ScrollContainer sc && sc.GetVScrollBar().MaxValue - sc.Size.Y > 1 || c is ItemList { } il && il.GetVScrollBar().Visible || c is Tree) return true;
        return false;
    }

    /// <summary>The pointer is over something that can scroll right now: a scroll box with more in it than shows, or a
    /// list, table or text box with a scroll bar in use.</summary>
    private bool OverScrollable()
    {
        for (Node? n = Hovered(); n is Control c; n = n.GetParent())
        {
            if (c is Battle.BattleScreen) return false; // the table itself
            switch (c)
            {
                case ScrollContainer sc when sc.GetVScrollBar().MaxValue - sc.GetVScrollBar().Page > 1:
                case ItemList il when il.GetVScrollBar().Visible:
                case Tree:
                case TextEdit te when te.GetVScrollBar().Visible:
                case RichTextLabel rt when rt.GetVScrollBar().Visible:
                    return true;
            }
        }
        return false;
    }

    /// <summary>The pointer pressed against a screen edge pans the battle camera that way.</summary>
    private Vector2 EdgePan()
    {
        const float edge = 18f;
        Vector2 size = ViewSize, d = Vector2.Zero;
        // Kai, 2026-11-25: the right edge no longer pans - the unit card and the panels live there, and the d-pad moves
        // the camera anyway.
        if (_ptr.X < edge) d.X = -1;
        if (_ptr.Y < edge) d.Y = -1; else if (_ptr.Y > size.Y - 1 - edge) d.Y = 1;
        return d;
    }

    private Vector2 ToWindow(Vector2 p) => GetViewport().GetFinalTransform() * p;

    private void SendMotion(Vector2 rel)
    {
        Warp(_ptr);
        Vector2 w = ToWindow(_ptr);
        GInput.ParseInputEvent(new InputEventMouseMotion { Position = w, GlobalPosition = w, Relative = rel, ButtonMask = _mask, Device = Synth });
    }

    private void Mouse(MouseButton button, bool pressed, bool shift = false)
    {
        MouseButtonMask bit = button == MouseButton.Left ? MouseButtonMask.Left : button == MouseButton.Right ? MouseButtonMask.Right : 0;
        if (pressed == ((_mask & bit) != 0)) return;
        _mask = pressed ? _mask | bit : _mask & ~bit;
        Vector2 w = ToWindow(_ptr);
        GInput.ParseInputEvent(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed, Position = w, GlobalPosition = w, ButtonMask = _mask, Device = Synth, ShiftPressed = shift });
    }

    /// <summary>Lets go of a held pointer button (screen changed, mode swapped, back on the mouse) so nothing sticks down.</summary>
    private void ReleaseMouse()
    {
        if ((_mask & MouseButtonMask.Left) != 0) Mouse(MouseButton.Left, false);
        if ((_mask & MouseButtonMask.Right) != 0) Mouse(MouseButton.Right, false);
    }

    /// <summary>Wheel clicks at the pointer, about 12 a second at full push (<paramref name="rate"/> &lt; 0 = up).</summary>
    private void Wheel(float rate, double delta)
    {
        if (Math.Abs(rate) < 0.05f) { _wheelAcc = 0; return; }
        _wheelAcc += Math.Abs(rate) * delta * 12;
        while (_wheelAcc >= 1)
        {
            _wheelAcc -= 1;
            Vector2 w = ToWindow(_ptr);
            MouseButton b = rate < 0 ? MouseButton.WheelUp : MouseButton.WheelDown;
            GInput.ParseInputEvent(new InputEventMouseButton { ButtonIndex = b, Pressed = true, Factor = 1, Position = w, GlobalPosition = w, ButtonMask = _mask, Device = Synth });
            GInput.ParseInputEvent(new InputEventMouseButton { ButtonIndex = b, Pressed = false, Factor = 1, Position = w, GlobalPosition = w, ButtonMask = _mask, Device = Synth });
        }
    }

    /// <summary>The pointer is over a view that zooms with the wheel (meta "pad_zoom" on it or a parent).</summary>
    private bool OverZoomSurface()
    {
        for (Node? n = Hovered(); n != null; n = n.GetParent())
            if (n is Control c && c.HasMeta("pad_zoom")) return true;
        return false;
    }

    private static void SendKey(Key key, bool pressed)
    {
        GInput.ParseInputEvent(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed, Device = Synth });
    }

    // ================================================================== menu highlight

    /// <summary>What has the keyboard / pad highlight: inside the dialog in front when one is open (each dialog keeps its
    /// own highlight - the main screen's says nothing about it), else on the screen.</summary>
    public Control? Focused()
    {
        foreach (Window w in OpenWindows())
            if (w.GuiGetFocusOwner() is { } f) return f;
        return GetViewport().GuiGetFocusOwner();
    }

    /// <summary>What the pointer is over: a control in a dialog in front when the pointer is on it, else on the screen.</summary>
    public Control? Hovered()
    {
        foreach (Window w in OpenWindows())
            if (w.IsEmbedded() && new Rect2(PadOverlay.WindowOffset(w), w.Size).HasPoint(_ptr))
                return w.GuiGetHoveredControl();
        return GetViewport().GuiGetHoveredControl();
    }

    private readonly List<WeakRef> _windows = new();

    /// <summary>The dialogs and popup windows showing now, newest first - wherever in the tree they were added (a
    /// screen's own "Leave without saving?" dialog is its child, not the root's: the highlight stayed behind it).</summary>
    public IEnumerable<Window> OpenWindows()
    {
        _windows.RemoveAll(r => r.GetRef().AsGodotObject() is not Window w || !IsInstanceValid(w));
        for (int i = _windows.Count - 1; i >= 0; i--)
            if (_windows[i].GetRef().AsGodotObject() is Window { Visible: true } w && w.IsInsideTree()) yield return w;
    }

    /// <summary>Nothing is highlighted, or what is can't be seen (its screen or tab closed).</summary>
    private bool NeedsFocus()
    {
        Control? f = Focused();
        if (f == null || !f.IsVisibleInTree()) return true;
        Node? root = ActiveRoot();
        return root != null && !root.IsAncestorOf(f);
    }

    /// <summary>What the highlight should stay inside: an open popup window, else a popup laid over the screen
    /// (the Join popup), else the screen itself.</summary>
    private Node? ActiveRoot()
    {
        foreach (Window w in OpenWindows())
            if (HasFocusable(w)) return w;
        Control? top = App.I.TopScreen;
        if (top == null) return null;
        float screenArea = ViewSize.X * ViewSize.Y;
        foreach (Control c in TopLevelPieces(top).Reverse())
        {
            if (!c.IsVisibleInTree()) continue;
            Vector2 s = c.GetGlobalRect().Size;
            if (s.X * s.Y >= screenArea * 0.1f && HasFocusable(c)) return c;
        }
        return top;
    }

    private static IEnumerable<Control> TopLevelPieces(Control top)
    {
        foreach (Node n in top.GetChildren())
        {
            if (n is Control c) yield return c;
            else if (n is CanvasLayer { Visible: true } layer)
                foreach (Node ln in layer.GetChildren()) if (ln is Control lc) yield return lc;
        }
    }

    private static bool CanFocus(Control c) =>
        c.IsVisibleInTree() && c is not ScrollBar && (c.FocusMode != Control.FocusModeEnum.None) && c is not BaseButton { Disabled: true }
        && (c is BaseButton or Slider or SpinBox or LineEdit or TextEdit or ItemList or Tree or TabBar || c.HasMeta(PadTip));

    /// <summary>Marks a control opened to the highlight only for its hover text / click (it is not a button).</summary>
    private const string PadTip = "pad_tip";

    private static bool HasFocusable(Node n)
    {
        if (n is Control c && (CanFocus(c) || (c.IsVisibleInTree() && Opens(c)))) return true;
        foreach (Node child in n.GetChildren()) if (HasFocusable(child)) return true;
        return false;
    }

    /// <summary>Controls the highlight can reach once opened up (they were made mouse-only).</summary>
    private static bool Opens(Control c) => c is BaseButton { Disabled: false } or Slider { Editable: true } or TabBar or ItemList;

    /// <summary>Puts the highlight on the screen's first button - one marked <c>pad_first</c>, else the top-left one (or
    /// the one nearest <paramref name="near"/>).</summary>
    public bool FocusDefault(Vector2? near = null, Node? within = null)
    {
        if (!Pad.Prefs.Enabled || (within ?? ActiveRoot()) is not { } root) return false;
        Unlock(root);
        List<Control> all = Focusables(root).ToList();
        if (all.Count == 0) return false;
        // The screen's content first: Back and the tab strip are one press away, not where a screen should open.
        List<Control> content = all.Where(c => c is not TabBar && !c.Name.ToString().Equals("Back", StringComparison.OrdinalIgnoreCase)).ToList();
        if (content.Count > 0 && near == null) all = content;
        Control pick = all.FirstOrDefault(c => c.HasMeta("pad_first"))
            ?? (near is { } p ? all.MinBy(c => PadOverlay.RootRect(c).GetCenter().DistanceSquaredTo(p))!
                : all.MinBy(c => (Mathf.Round(c.GetGlobalRect().Position.Y / 40f), c.GetGlobalRect().Position.X))!);
        pick.GrabFocus();
        EnsureVisible(pick);
        return true;
    }

    private Vector2? _repeatDir;
    private double _repeatIn;
    private Vector2 _stickDir;

    private static Vector2? Dir(PadButton b) => b switch
    {
        PadButton.DUp => Vector2.Up, PadButton.DDown => Vector2.Down, PadButton.DLeft => Vector2.Left, PadButton.DRight => Vector2.Right, _ => null,
    };

    /// <summary>The left stick in menu mode: one step when pushed past half-way, then repeating while held.</summary>
    private void StickNavigate(Vector2 stick, double delta)
    {
        Vector2 dir = stick.Length() < 0.55f ? Vector2.Zero
            : Math.Abs(stick.X) > Math.Abs(stick.Y) ? new Vector2(Math.Sign(stick.X), 0) : new Vector2(0, Math.Sign(stick.Y));
        if (dir == Vector2.Zero) { _stickDir = Vector2.Zero; return; }
        if (dir != _stickDir) { _stickDir = dir; _stickIn = 0.38; Navigate(dir); return; }
        _stickIn -= delta;
        if (_stickIn <= 0) { Navigate(dir); _stickIn = 0.11; }
    }

    private double _stickIn;

    /// <summary>Moves the highlight to the nearest control that way, among those on the popup or screen in front.
    /// Nothing highlighted yet: highlights the screen's first button instead.</summary>
    private void Navigate(Vector2 dir)
    {
        if (NeedsFocus()) { FocusDefault(); return; }
        // Up / down in a list or table moves through its rows (Kai, 2026-11-24: the army lists table took the highlight
        // as one block). A picks the row (Godot's own: it activates the selected row). Past the first / last row the
        // highlight leaves the list as usual.
        if (dir.Y != 0 && Focused() is { } owner && StepRow(owner, (int)dir.Y)) return;
        // Left / right on a slider moves the slider (one step of about a twentieth of its range), not the highlight.
        if (dir.X != 0 && Focused() is Godot.Range range && range is HSlider { Editable: true } or SpinBox { Editable: true })
        {
            double step = Math.Max(range.Step, (range.MaxValue - range.MinValue) / 20.0);
            range.Value = Math.Clamp(range.Value + step * Math.Sign(dir.X), range.MinValue, range.MaxValue);
            return;
        }
        if (ActiveRoot() is not { } root || Focused() is not { } from) return;
        Unlock(root);
        Rect2 a = from.GetGlobalRect();
        Vector2 ac = a.GetCenter();
        // Two passes (Kai, 2026-11-24: right sometimes went up-right, left went down). First, anything straight that
        // way - overlapping this button across the move, like a beam - the nearest wins. Only when nothing is straight
        // that way, the nearest inside a cone that way, with going off to the side counted double.
        Control? beam = null, cone = null;
        float beamBest = float.MaxValue, coneBest = float.MaxValue;
        Vector2 across = new(Math.Abs(dir.Y), Math.Abs(dir.X));
        foreach (Control c in Focusables(root))
        {
            if (c == from || c.IsAncestorOf(from) || from.IsAncestorOf(c)) continue;
            Rect2 r = c.GetGlobalRect();
            Vector2 rc = r.GetCenter();
            float along = (rc - ac).Dot(dir);
            if (along <= 4) continue;
            float edgeGap = dir.X != 0
                ? (dir.X > 0 ? r.Position.X - a.End.X : a.Position.X - r.End.X)
                : (dir.Y > 0 ? r.Position.Y - a.End.Y : a.Position.Y - r.End.Y);
            // Overlapping back the other way by more than half: it's beside this one, not past it.
            if (edgeGap < -Math.Min(dir.X != 0 ? a.Size.X : a.Size.Y, dir.X != 0 ? r.Size.X : r.Size.Y) * 0.5f) continue;
            float side = dir.X != 0
                ? Math.Max(0, Math.Max(r.Position.Y - a.End.Y, a.Position.Y - r.End.Y))
                : Math.Max(0, Math.Max(r.Position.X - a.End.X, a.Position.X - r.End.X));
            float offCentre = Math.Abs((rc - ac).Dot(across));
            if (side <= 0)
            {
                float score = Math.Max(edgeGap, 0) + offCentre * 0.05f;
                if (score < beamBest) { beamBest = score; beam = c; }
            }
            else if (offCentre <= along * 1.5f)
            {
                float score = Math.Max(edgeGap, 0) + side * 2f + offCentre * 0.25f;
                if (score < coneBest) { coneBest = score; cone = c; }
            }
        }
        Control? best = beam ?? cone;
        if (best == null) return;
        best.GrabFocus();
        EnsureVisible(best);
    }

    /// <summary>One row up or down in a focused <see cref="Tree"/> or <see cref="ItemList"/>. False when there's no row that
    /// way (the highlight moves on instead).</summary>
    private static bool StepRow(Control owner, int step)
    {
        if (owner is Tree tree)
        {
            TreeItem? at = tree.GetSelected();
            TreeItem? next = at == null ? FirstRow(tree) : step > 0 ? at.GetNextVisible() : at.GetPrevVisible();
            while (next != null && !next.IsSelectable(0)) next = step > 0 ? next.GetNextVisible() : next.GetPrevVisible();
            if (next == null || (step < 0 && next == tree.GetRoot() && tree.HideRoot)) return false;
            next.Select(0);
            tree.ScrollToItem(next);
            return true;
        }
        if (owner is ItemList list && list.ItemCount > 0)
        {
            int[] sel = list.GetSelectedItems();
            int i = sel.Length == 0 ? (step > 0 ? 0 : -1) : sel[0] + step;
            while (i >= 0 && i < list.ItemCount && list.IsItemDisabled(i)) i += step;
            if (i < 0 || i >= list.ItemCount) return false;
            list.Select(i);
            list.EnsureCurrentIsVisible();
            list.EmitSignal(ItemList.SignalName.ItemSelected, i);
            return true;
        }
        return false;
    }

    private static TreeItem? FirstRow(Tree tree)
    {
        TreeItem? r = tree.GetRoot();
        if (r == null) return null;
        return tree.HideRoot ? r.GetFirstChild() : r;
    }

    /// <summary>Scrolls every list the control sits in so it can be seen (screens' own scroll boxes don't always follow).</summary>
    private static void EnsureVisible(Control c)
    {
        for (Node? n = c.GetParent(); n != null; n = n.GetParent())
            if (n is ScrollContainer sc) sc.EnsureControlVisible(c);
    }

    private IEnumerable<Control> Focusables(Node root)
    {
        var all = new List<Control>();
        void Collect(Node n)
        {
            if (n is Control c)
            {
                if (!c.IsVisibleInTree()) return;
                if (CanFocus(c)) all.Add(c);
            }
            foreach (Node child in n.GetChildren()) Collect(child);
        }
        Collect(root);
        return all;
    }

    /// <summary>Opens mouse-only controls under <paramref name="root"/> to the highlight while the pad is in use, and has
    /// scroll boxes follow it. <see cref="Relock"/> puts them back once the mouse is used again.</summary>
    private void Unlock(Node root)
    {
        void Walk(Node n)
        {
            if (n is Control c)
            {
                if (!c.IsVisibleInTree()) return;
                if (c.FocusMode == Control.FocusModeEnum.None && Opens(c))
                {
                    _unlocked.Add((WeakRef(c)!, c.FocusMode));
                    c.FocusMode = Control.FocusModeEnum.All;
                }
                // In a battle, anything with hover text the mouse can reach (unit card rules and weapons, army list rows,
                // report lines with dice) can take the highlight too, so the highlight shows its hover text.
                else if (InBattle && c.FocusMode == Control.FocusModeEnum.None && c.MouseFilter != Control.MouseFilterEnum.Ignore
                         && !string.IsNullOrEmpty(c.TooltipText) && c is not BaseButton and not ScrollBar)
                {
                    _unlocked.Add((WeakRef(c)!, c.FocusMode));
                    c.FocusMode = Control.FocusModeEnum.All;
                    c.SetMeta(PadTip, true);
                }
                if (c is ScrollContainer sc) sc.FollowFocus = true;
            }
            foreach (Node child in n.GetChildren()) Walk(child);
        }
        Walk(root);
    }

    private void Relock()
    {
        foreach (var (r, was) in _unlocked)
            if (r.GetRef().AsGodotObject() is Control c && IsInstanceValid(c))
            {
                if (c.HasFocus()) c.ReleaseFocus();
                c.FocusMode = was;
            }
        _unlocked.Clear();
    }

    /// <summary>LB / RB in the battle: the highlight goes to the next / previous panel that has something to highlight.
    /// False when a popup in front has the highlight (LB / RB change its tabs instead).</summary>
    private bool CyclePanel(IPadPanels screen, int dir, bool pressed)
    {
        foreach (Window w in OpenWindows())
            if (HasFocusable(w)) return false;
        var list = screen.PadPanels.Where(p => IsInstanceValid(p.Panel)).ToList();
        if (list.Count == 0) return false;
        Control? owner = Focused();
        bool ownerShown = owner != null && owner.IsVisibleInTree();
        int at = ownerShown ? list.FindIndex(p => p.Panel.IsAncestorOf(owner!)) : -1;
        // The highlight is on something that isn't one of the panels (the Esc menu, a decision laid over the table).
        if (ownerShown && at < 0 && InPopup(owner!)) return false;
        if (!pressed) return true;
        int start = at < 0 ? (dir > 0 ? -1 : 0) : at;
        for (int i = 1; i <= list.Count; i++)
        {
            var (name, panel) = list[((start + dir * i) % list.Count + list.Count) % list.Count];
            if (!panel.IsVisibleInTree()) continue;
            Unlock(panel);
            if (!Focusables(panel).Any()) continue;
            if (_panelFocus.TryGetValue(panel, out WeakRef? was) && was.GetRef().AsGodotObject() is Control last
                && IsInstanceValid(last) && last.IsVisibleInTree() && CanFocus(last) && panel.IsAncestorOf(last))
            {
                last.GrabFocus();
                EnsureVisible(last);
            }
            else FocusDefault(within: panel);
            if (owner != null && at >= 0 && IsInstanceValid(owner)) _panelFocus[list[at].Panel] = WeakRef(owner)!;
            Hud.UiSound.Click();
            _overlay.Toast(name);
            return true;
        }
        return true;
    }

    /// <summary>The control sits in a big piece laid over the screen (the Esc menu's veil, a relic or doctrine picker),
    /// not in the screen's own panels.</summary>
    private bool InPopup(Control c)
    {
        float screenArea = ViewSize.X * ViewSize.Y;
        for (Node? n = c; n != null && n != App.I.TopScreen; n = n.GetParent())
            if (n is Control piece && piece.GetParent() is { } parent && (parent == App.I.TopScreen || parent is CanvasLayer))
            {
                Vector2 size = piece.GetGlobalRect().Size;
                return size.X * size.Y >= screenArea * 0.4f && piece.Name != "Hud" && piece.Name != Hud.ScreenFrame.FrameNode;
            }
        return false;
    }

    /// <summary>The battle panel the menu highlight is in (for its glow), or null.</summary>
    public Rect2? ActivePanelRect()
    {
        if (PointerMode || !InBattle || App.I.TopScreen is not IPadPanels screen) return null;
        if (Focused() is not { } owner || !owner.IsVisibleInTree()) return null;
        foreach (var (_, panel) in screen.PadPanels)
            if (IsInstanceValid(panel) && panel.IsVisibleInTree() && panel.IsAncestorOf(owner)) return panel.GetGlobalRect();
        return null;
    }

    /// <summary>Where the highlight was in each battle panel, so LB / RB come back to the same spot.</summary>
    private readonly Dictionary<Control, WeakRef> _panelFocus = new();

    /// <summary>LB / RB: the tab strip the highlight (or pointer) is in, else the screen's main one.</summary>
    private void SwitchTab(int dir)
    {
        Node? from = PointerMode ? Hovered() : Focused();
        TabContainer? tabs = null;
        for (Node? n = from; n != null && tabs == null; n = n.GetParent()) tabs = n as TabContainer;
        if (tabs == null && ActiveRoot() is { } root)
            tabs = Descendants<TabContainer>(root).Where(t => t.IsVisibleInTree()).MaxBy(t => t.Size.X * t.Size.Y);
        if (tabs == null || tabs.GetTabCount() < 2) return;
        int count = tabs.GetTabCount(), at = tabs.CurrentTab;
        for (int i = 0; i < count; i++)
        {
            at = (at + dir + count) % count;
            if (!tabs.IsTabDisabled(at) && !tabs.IsTabHidden(at)) break;
        }
        tabs.CurrentTab = at;
        Hud.UiSound.Click();
        if (!PointerMode && tabs.GetCurrentTabControl() is { } page)
            GetTree().CreateTimer(0.03).Timeout += () =>
            {
                Control? f = Focused();
                if (f == null || !f.IsVisibleInTree() || f is TabBar) FocusDefault(within: page);
            };
    }

    /// <summary>The right stick / triggers in menu mode: scroll the list the highlight is in, else the screen's biggest.</summary>
    private void ScrollFocused(float dy)
    {
        ScrollContainer? sc = null;
        for (Node? n = Focused(); n != null && sc == null; n = n.GetParent())
            if (n is ScrollContainer s && s.GetVScrollBar().MaxValue > s.Size.Y) sc = s;
        if (sc == null && ActiveRoot() is { } root)
            sc = Descendants<ScrollContainer>(root).Where(s => s.IsVisibleInTree() && s.GetVScrollBar().MaxValue > s.Size.Y).MaxBy(s => s.Size.X * s.Size.Y);
        if (sc == null) return;
        _scrollCarry += dy;
        int whole = (int)_scrollCarry;
        _scrollCarry -= whole;
        sc.ScrollVertical += whole;
    }

    private float _scrollCarry;

    private static IEnumerable<T> Descendants<T>(Node n) where T : Node
    {
        foreach (Node c in n.GetChildren())
        {
            if (c is T t) yield return t;
            foreach (T d in Descendants<T>(c)) yield return d;
        }
    }

    /// <summary>The highlighted thing's hover text, for Y held (its own, else the nearest row's around it).</summary>
    public string? FocusedInfo(out Rect2 where)
    {
        where = default;
        Control? f = Focused();
        if (f == null || !f.IsVisibleInTree()) return null;
        where = PadOverlay.RootRect(f);
        for (Node? n = f; n is Control c; n = n.GetParent())
        {
            string tip = c.GetTooltip(c.Size / 2);
            if (!string.IsNullOrWhiteSpace(tip)) return tip;
        }
        return null;
    }

    // ================================================================== test driver

    /// <summary>ScriptedRun "pad:A" / "pad:A+" (hold) / "pad:A-" (let go): sent as a real pad event, so the test goes
    /// through exactly the path a controller does.</summary>
    public void TestButton(PadButton b, bool? hold, int device = 0)
    {
        void Send(bool pressed)
        {
            InputEvent e = b switch
            {
                PadButton.LT => new InputEventJoypadMotion { Axis = JoyAxis.TriggerLeft, AxisValue = pressed ? 1 : 0 },
                PadButton.RT => new InputEventJoypadMotion { Axis = JoyAxis.TriggerRight, AxisValue = pressed ? 1 : 0 },
                _ => new InputEventJoypadButton { ButtonIndex = ToJoy(b), Pressed = pressed, Pressure = pressed ? 1 : 0 },
            };
            e.Device = device;
            GInput.ParseInputEvent(e);
        }
        if (hold != false) Send(true);
        if (hold != true) Send(false);
        GetTree().CreateTimer(0.15).Timeout += () => GD.Print($"Pad test {b}@{device}: focus = {Focused()?.Name ?? "none"} at {Focused()?.GetGlobalRect().Position.ToString() ?? "-"}, root = {ActiveRoot()?.Name}, held = {_heldName}, pointer mode = {PointerMode}, turn pad = {TurnDevice()?.ToString() ?? "any"} ({TurnName() ?? "-"})");
    }

    private static JoyButton ToJoy(PadButton b) => b switch
    {
        PadButton.A => JoyButton.A, PadButton.B => JoyButton.B, PadButton.X => JoyButton.X, PadButton.Y => JoyButton.Y,
        PadButton.LB => JoyButton.LeftShoulder, PadButton.RB => JoyButton.RightShoulder,
        PadButton.LStick => JoyButton.LeftStick, PadButton.RStick => JoyButton.RightStick,
        PadButton.Back => JoyButton.Back, PadButton.Start => JoyButton.Start,
        PadButton.DUp => JoyButton.DpadUp, PadButton.DDown => JoyButton.DpadDown,
        PadButton.DLeft => JoyButton.DpadLeft, _ => JoyButton.DpadRight,
    };

    /// <summary>ScriptedRun "padstick:x;y" / "padrstick:x;y": hold a stick there (after the deadzone; "padstick:" alone lets go).</summary>
    public static Vector2? TestLeftStick { get; set; }
    public static Vector2? TestRightStick { get; set; }

    /// <summary>ScriptedRun "padptr:x;y": put the pointer there (canvas coordinates).</summary>
    public void TestPointer(Vector2 at)
    {
        SetActive(true);
        Vector2 rel = at - _ptr;
        _ptr = at;
        _ptrPlaced = true;
        SendMotion(rel);
    }
}
