using UnityEngine;

/// Vega's tutorial (Vega is the ship's onboard assistant, voiced by an ElevenLabs voice; see tools/gen-voice.ps1),
/// rewritten 2027-01-01 (the user's: fifteen steps were too long, too wordy and mostly silent; "short run, tips later").
/// Two parts. The questline is one lap of the game, each step one thing to do: launch, fly to a marked copper rock, cut
/// it, dock, warp to the Hub, sell, buy an upgrade, and a closing card. Progress is State.tut (-1 once finished or
/// skipped). Everything else (the radar, the burner, the cockpit, the storage, raiders, flares, the Front) is a tip: the
/// same card, shown once, the first time the thing comes up after the questline, gone on its own or when the pilot does
/// it, and never shown to a pilot who already has. The tips seen are the bits of State.tips.
/// A step speaks Sfx/tut_<id> and a tip Sfx/vega_tip_<id>; one not recorded yet is silent. The card stays at two lines of
/// text (about 115 characters): any longer and it covers the hangar window's tabs.
public class Tutorial
{
    public const int VERSION = 2;   // the questline a save's step number belongs to: an unfinished older one starts over

    public class Step
    {
        public string id, title, text, wait, ring, ring2;   // ring: the HUD piece the card points at (Hud._ringTargets)
        public bool final;
        public Step(string id, string title, string text, string wait = null, bool final = false, string ring = null, string ring2 = null) { this.id = id; this.title = title; this.text = text; this.wait = wait; this.final = final; this.ring = ring; this.ring2 = ring2; }
        public bool Auto { get { return !final; } }
    }

    public static readonly Step[] STEPS =
    {
        new Step("hello", "Welcome aboard", "Vega here, your ship's computer. Press Enter and we're off.", "press Enter to launch", false, "depart"),
        new Step("fly", "Fly to the rock", "Steer with the mouse. W speeds up, S slows down. Fly to the marked copper rock.", "reach the marked rock"),
        new Step("drill", "Cut it open", "Aim at the rock and hold the left mouse button. The glowing seam cuts fastest, and the ore flies to you.", "collect the copper"),
        new Step("home", "Head home", "Good haul. Follow the CARGO SHIP marker and press H when you're close. I'll dock us.", "dock with the cargo ship", false, "marker"),
        new Step("warp", "To the Hub", "Ore only sells at the Hub. Press H again and the cargo ship takes us there.", "press H to warp", false, "warp"),
        new Step("sell", "Sell the haul", "Welcome to the Hub. Press Sell all to turn that ore into credits.", "press Sell all", false, "sell"),
        new Step("refit", "Spend it", "Now open Ship upgrades and buy one. A bigger fuel tank or cargo hold is a good start.", "buy an upgrade", false, "shiptab"),
        new Step("loop", "You've got it", "That's the loop: mine, sell, upgrade. Save 250,000 credits and a jump drive takes us out of here.", null, true),
    };

    /// The order is the bit in State.tips: add new ones at the end.
    public static readonly Step[] TIPS =
    {
        new Step("radar", "Find ore", "Press R to pulse the radar. Ore rocks light up with their range."),
        new Step("boost", "Long way out", "Hold Shift for the afterburner. Hold Space to cut the engine and drift."),
        new Step("cockpit", "The cockpit", "Press P to fly from the cockpit. Hold the right mouse button to look around."),
        new Step("stow", "Room for more", "Press E to stow ore in the cargo ship, then go back out. It all sells together at the Hub."),
        new Step("raiders", "Raiders", "Press 2 for the autocannon or 3 for rockets, and fire with the left mouse button. Z locks a target.", null, false, "weapon"),
        new Step("flares", "Rocket inbound", "Press B to drop a flare. The rocket will chase that instead of us."),
        new Step("front", "The Front", "Kill their fighters to fill the meter. When it's full, their battleship is open to attack."),
    };
    const int RADAR = 0, BOOST = 1, COCKPIT = 2, STOW = 3, RAIDERS = 4, FLARES = 5, FRONT = 6;

    public const float HAUL = 20f;       // copper enough to sell for a first upgrade, whatever the market says
    const float TIP_TIME = 12f;          // how long a tip stays if the pilot does not do it
    const float TIP_GAP = 30f;           // quiet between tips; raiders, a rocket and the Front do not wait for it
    const float ROCK_WAIT = 6f;          // after the marked rock breaks: its ore is on the way, so no new one is marked yet

    public Game game;
    public Ship ship;
    public Hud hud;
    int _shown = -1;                     // the step on the card
    int _tip = -1;                       // the tip on the card
    float _tipT, _gap, _air;
    bool _cockpit0;
    int _flares0;
    float _earned0 = -1f;
    int _levels0 = -1;
    float _haul0;                        // the copper already aboard when the tutorial is run again: it does not count as the haul
    int _rock = -1;
    float _rockT;

    public bool Active { get { return State.tut >= 0; } }
    public bool CardUp { get { return Active || _tip >= 0; } }
    public int StepIndex { get { return State.tut; } }
    static Step Current { get { return STEPS[Mathf.Clamp(State.tut, 0, STEPS.Length - 1)]; } }
    /// Enter is the closing card's Finish: the ship must not take it as Depart (every other step leaves Enter alone).
    public bool WantsEnter { get { return Active && Current.final; } }

    /// The rock the HUD marks, -1 for none.
    public int GuideRock { get { return Active && !ship.docked && (Current.id == "fly" || Current.id == "drill") ? _rock : -1; } }

    /// The copper rock to send a new pilot to: a small one (it breaks in one go and gives up all its ore) with a haul in
    /// it, the nearest, with those ahead of the nose preferred, and far enough off that there is some flying to do.
    public static int PickRock(Belt belt, Vector3 from, Vector3 fwd)
    {
        int copper = Data.OreIndex("copper"), best = -1;
        float bs = float.PositiveInfinity;
        for (int i = 0; i < belt.count; i++)
        {
            if (!belt.alive[i] || belt.ore[i] != copper || belt.cls[i] != 0 || belt.amount[i] < HAUL * 1.25f) continue;
            var to = belt.RockPos(i) - from;
            float d = to.magnitude;
            if (d < 3000f) continue;
            float s = d * (1.5f - 0.5f * Vector3.Dot(to / d, fwd));
            if (s < bs) { bs = s; best = i; }
        }
        return best;
    }

    static float Copper { get { return State.cargo["copper"] + State.store["copper"]; } }
    float Haul { get { return Copper - _haul0; } }
    static float Aboard { get { return State.CargoTotal() + State.StoreTotal(); } }

    static int Levels()
    {
        int n = 0;
        foreach (var k in Data.UPGRADE_KEYS) n += State.up[k];
        foreach (var k in Data.DEPOT_KEYS) n += State.depot[k];
        return n;
    }

    /// Whether any ship upgrade is within the pilot's means: with none, the upgrade step has nothing to wait for.
    static bool CanBuy()
    {
        foreach (var k in Data.UPGRADE_KEYS)
        {
            var c = Data.UPGRADES[k].costs;
            if (State.up[k] < c.Length && State.credits >= c[State.up[k]]) return true;
        }
        return false;
    }

    bool InBelt { get { return !game.zone.hub && !game.zone.battle; } }

    bool Done(Step s)
    {
        switch (s.id)
        {
            case "hello": return !ship.docked && ship.cut == null;
            case "fly": return Haul >= 1f || (_rock >= 0 && !ship.docked && (game.belt.RockPos(_rock) - ship.TruePos).magnitude - game.belt.radius[_rock] < State.Stat("range").reach * 0.85f);
            case "drill": return Haul >= HAUL;
            case "home": return ship.docked;
            case "warp": return game.zone.hub && ship.docked;
            case "sell": return State.earned > _earned0 + 0.5f;
            case "refit": return Levels() > _levels0 || !CanBuy();
        }
        return false;
    }

    /// What the card says it is waiting for: the step's own line, or what is in the way of it.
    string Wait(Step s)
    {
        switch (s.id)
        {
            case "hello":
                if (ship.hold) return "press N and warp to the Kessler Belt";   // off the Hub nothing launches
                break;
            case "fly":
            case "drill":
                if (!InBelt) return ship.docked ? "press N and warp to the Kessler Belt" : "dock, then warp to the Kessler Belt";
                if (ship.docked) return "press Enter to launch";
                if (s.id == "drill" && ship.weapon != "laser") return "press 1 for the mining laser";
                if (s.id == "drill" && Haul >= 1f) return "collect the copper · " + Mathf.FloorToInt(Haul) + " / " + Mathf.RoundToInt(HAUL);
                break;
            case "home":
                return (ship.TruePos - game.carrier.truePos).magnitude < Data.DOCK_RANGE ? "press H to dock" : "get within " + Data.Fm(Data.DOCK_RANGE) + " m, then press H";
            case "warp":
                if (!ship.docked) return "dock, then press H again";
                break;
            case "sell":
            case "refit":
                if (ship.docked && !hud.InvOpen) return "press Tab for the hangar window";
                break;
        }
        return s.wait;
    }

    public void Update(float dt)
    {
        if (Active) { _tip = -1; TickSteps(dt); }
        else
        {
            if (_shown != -1) { _shown = -1; hud.ShowTutorial(null, 0); }
            TickTips(dt);
        }
    }

    void TickSteps(float dt)
    {
        var s = Current;
        _haul0 = Mathf.Min(_haul0, Copper);   // sold or jettisoned since: what is left is all that was there
        if (s.id == "hello") _rock = -1;       // a new pilot, a new rock
        // the ore is gone (jettisoned, or lost with the ship) before it was sold: back to the cutting
        if ((s.id == "home" || s.id == "warp" || s.id == "sell") && Aboard < 1f && !(s.id == "sell" && _earned0 >= 0f && State.earned > _earned0 + 0.5f))
        {
            for (int k = 0; k < STEPS.Length; k++) if (STEPS[k].id == "fly") State.tut = k;
            Begin();
            s = Current;
        }
        if (_shown != State.tut)
        {
            _shown = State.tut;
            _earned0 = State.earned;
            _levels0 = Levels();
            hud.ShowTutorial(s, _shown + 1);
            Debug.Log("tutorial: show " + s.id);
            Speak();
        }
        if (s.id == "fly" || s.id == "drill") TickRock(dt);
        // the card stands aside for cutscenes and the map
        hud.TutorialHidden(ship.InCinematic || hud.MapOpen);
        if (s.final) { if (Input.GetKeyDown(KeyCode.Return)) Advance(); return; }
        hud.TutorialWait(Wait(s));
        if (Done(s)) Advance();
    }

    /// Keeps a rock marked while there is copper to find: the first as the ship comes free of the hangar, another if that
    /// one is broken and its ore did not make the haul.
    void TickRock(float dt)
    {
        if (ship.docked || !InBelt) { _rock = -1; _rockT = 0f; return; }
        if (_rock >= 0 && !game.belt.alive[_rock]) { _rock = -1; _rockT = ROCK_WAIT; }
        if (_rock >= 0) return;
        _rockT -= dt;
        if (_rockT > 0f) return;
        _rock = PickRock(game.belt, ship.TruePos, ship.Forward);
        _rockT = ROCK_WAIT;
    }

    // ---- the tips
    bool Seen(int i) { return (State.tips & (1 << i)) != 0; }
    void See(int i) { State.tips |= 1 << i; }

    void TickTips(float dt)
    {
        if (State.sandbox) return;   // the tests have no use for them, and could not remember them
        bool flying = !ship.docked && !ship.InCinematic && ship.CanFly;
        bool calm = game.raiders.threat == 0;
        _air = flying ? _air + dt : 0f;
        if (_gap > 0f) _gap -= dt;
        // what the pilot already does needs no tip
        if (_tip < 0)
        {
            if (ship.radarPulsed) See(RADAR);
            if (ship.afterburning || ship.drifting) See(BOOST);
            if (State.cockpitView) See(COCKPIT);
            if (State.StoreTotal() > 0.5f) See(STOW);
        }
        // the ones that will not wait, then the quiet ones
        int want = -1;
        if (!Seen(FLARES) && flying && game.raiders.HostileRockets > 0) want = FLARES;
        else if (!Seen(RAIDERS) && flying && !calm && !game.zone.battle) want = RAIDERS;
        else if (!Seen(FRONT) && game.zone.battle && !ship.InCinematic) want = FRONT;
        else if (_tip < 0 && _gap <= 0f && calm && InBelt)
        {
            if (!Seen(STOW) && ship.docked && State.CargoTotal() > 0.5f) want = STOW;
            else if (!Seen(RADAR) && _air > 6f) want = RADAR;
            else if (!Seen(BOOST) && _air > 20f && (ship.TruePos - game.carrier.truePos).magnitude > 8000f) want = BOOST;
            else if (!Seen(COCKPIT) && _air > 40f) want = COCKPIT;
        }
        if (want >= 0 && (_tip < RAIDERS || want == FLARES)) ShowTip(want);   // a quiet tip gives way; an urgent one only to a rocket
        if (_tip < 0) return;
        _tipT += dt;
        hud.TutorialHidden(ship.InCinematic || hud.MapOpen);
        if (_tipT > TIP_TIME || TipDone()) HideTip();
    }

    bool TipDone()
    {
        switch (_tip)
        {
            case RADAR: return ship.radarPulsed;
            case BOOST: return _tipT > 3f && (ship.afterburning || ship.drifting);
            case COCKPIT: return State.cockpitView != _cockpit0;
            case STOW: return !ship.docked || State.CargoTotal() < 0.5f;
            case FLARES: return State.FlaresAboard < _flares0;
        }
        return false;
    }

    void ShowTip(int i)
    {
        _tip = i;
        _tipT = 0f;
        _cockpit0 = State.cockpitView;
        _flares0 = State.FlaresAboard;
        See(i);
        hud.ShowTutorial(TIPS[i], 0);
        Debug.Log("tutorial: tip " + TIPS[i].id);
        Audio.Say("vega_tip_" + TIPS[i].id);
    }

    void HideTip()
    {
        _tip = -1;
        _gap = TIP_GAP;
        hud.ShowTutorial(null, 0);
    }

    // ---- the card's buttons and the menu's
    public void Speak()
    {
        if (Active) Audio.Say("tut_" + Current.id);
        else if (_tip >= 0) Audio.Say("vega_tip_" + TIPS[_tip].id);
    }

    public void Advance()
    {
        if (!Active) return;
        if (Current.final)
        {
            State.tut = -1;
            _gap = TIP_GAP;
            Audio.Hush();
            Audio.Play("chime");
            hud.Toast("Tutorial complete", false);
            State.Save();
            return;
        }
        Audio.Play("chime");
        State.tut += 1;
        Begin();
        State.Save();
    }

    void Begin()
    {
        _rockT = 0f;
        ship.radarPulsed = false;
    }

    /// The card's corner link: ends the questline, or, on a tip, the rest of the tips.
    public void Skip()
    {
        Audio.Hush();
        if (Active)
        {
            State.tut = -1;
            _gap = TIP_GAP;
            hud.Toast("Tutorial skipped · tips will still come up", false);
        }
        else
        {
            State.tips = (1 << TIPS.Length) - 1;
            HideTip();
            hud.Toast("No more tips · Settings can run the tutorial again", false);
        }
        State.Save();
    }

    public void Restart()
    {
        State.tut = 0;
        State.tips = 0;
        _shown = -1;
        _rock = -1;
        _haul0 = Copper;
        Begin();
        State.Save();
    }
}
