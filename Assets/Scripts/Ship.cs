using UnityEngine.UI;
using System.Collections.Generic;
using UnityEngine;

/// The player's ship: the browser game's flight model (mouse yaw and pitch, W/S throttle, A/D roll, Shift afterburner,
/// the planet's pull, drag and the speed cap, the zone edge), the mining laser, the radar pulse, the chase camera, and
/// the cargo ship's hangar: approach control (E), the pad, and departure. The ship is a Unity transform in scene
/// space; true world coordinates are its position plus the floating origin.
public class Ship : MonoBehaviour
{
    public const float TURN = 25f * Mathf.Deg2Rad;   // yaw and pitch: 25 degrees a second at full deflection (2026-09-23, halved again at the user's word; 50 from 2026-09-15, 30 before)
    public const float DRIFT_TURN = 70f / 50f;   // the drift: the nose turns 1.4 times as fast, 35 degrees a second (the usual 25)
    public const float STEER_R = 0.34f;   // the mouse reaches full deflection this share of the screen height from the centre (2026-09-23, the user asked for a bigger curve, the ship turned too quickly on a little movement; 0.28 on 2026-09-22, the half width, 0.89 of the height, before)
    public const float STEER_EASE = 0.12f;   // the stick's ease, seconds: the turn rate reaches 63% of a new mouse position in this long (2026-09-22)
    float _yawS, _pitchS, _rollS;            // the eased stick
    public const float REPAIR_RATE = 6f;
    public const float TORCH_HULL_AT = 400f;   // the Unity spot light, which lights the hulls (the cargo ship, the raiders, the scrap), is set to match the rock beam at this range
    public const float TORCH_CD = 7000f, TORCH_REACH = 7000f, TORCH_HALF = Mathf.PI / 8f;   // the browser's flashlight at half its 14,000 cd (2026-09-17, the user's: the full strength blew a pale rock 400 u ahead out to white; a quarter left dark stone almost unlit), falling off as 1/d (decay 1), reach 7,000 u, half-angle pi/8; the rocks take it through their shader (Tick)
    public const float DEPART_DUR = 6.5f;   // the departure cutscene (2026-09-17, from a 5.2 s taxi; 9.5 s until 2026-09-18, the user's: shorter): the lift, the deck, the mouth, outside, then the swing in behind
    public const float WARP_DUR = 8.6f;
    public const float WARP_LOAD_AT = 4.3f;   // the screen is black from 4.2 s to 5.4 s; the zone swaps underneath

    public Vector3 vel;
    public float throttle;
    public bool overcharge, afterburning, thrusting, braking;
    public bool drifting;   // the drift (Space held): the engine cuts, the ship coasts on, the nose swings twice as fast
    public int target = -1;
    public bool laserOn, firing;
    public float radarCd;
    public bool radarPulsed;   // for the tutorial: R has been pressed since the step began
    public bool mouseSteer = true;   // off in the smoke run, where no one is holding the mouse
    public bool autoBurn;   // the tests' Shift: the burner lit without the key (2026-09-23)
    public bool autoFire;            // the smoke run holds the trigger
    public int scanCount = -1;
    public int scanNearest = -1;
    public float scanDist;
    public float shake;
    public float hitCd;

    // the hangar
    public bool docked;
    // on foot in the hangar (2026-10-21): G steps out of the docked ship, E by it climbs back in (Walker.cs)
    public Walker walker;
    public bool Walking { get { return walker != null && walker.Active; } }
    public Vector3 walkTestWish;   // a test: the walk's WASD held in this direction
    public bool hold;          // docked at the Hub holding station rather than on a hangar pad
    public int dockSide;
    public bool exitPending;    // just left the hangar: the mouth cannot capture the ship until it is clear of the corridor
    public bool flownOut;
    public float hangarT;
    bool _fuelDryWarned, _partsWarned, _warpVoiced;
    float _colonyAt = -1f;   // the colony call, a beat after docking at the Hub (the deck's intercom welcome on a docking was dropped on 2026-09-18, the user's)

    /// The approach or departure under approach control: a path in the carrier's frame flown over `dur` seconds.
    public class Cut
    {
        public string mode;      // "dock" or "depart"
        public int side, entry;
        public List<Vector3> pts;
        public float t, dur, pt;
        public string phase;     // dock: "fly" then "settle"
        public Vector3 hover, park;
        public Quaternion qEnd;
        public float speed;      // depart: the speed the path is flying, smoothed, for the hand-over
        public float u;          // depart: how far along the path, 0 to 1, which the shots cut on
        public bool passed;      // depart: through the mouth's field
    }
    public Cut cut;
    public float cutThrottle;   // depart: the engine note's throttle, rising as the ship goes out

    /// The jump between zones: a fade to black while the zone swaps underneath, then the arrival.
    public class Warp
    {
        public Data.Zone z;
        public float t;
        public bool loaded, skip, fromHold;
    }
    public Warp warp;
    /// The cargo ship's run to the raider outpost and back (2026-09-19, the user's: the outpost was too far to fly to). A
    /// docked ship rides along: a fade with the engines spooling, the carrier moved at the black, and it clears with the
    /// carrier on station off the outpost (or back on its orbit). The run out costs the cargo ship's fuel supply; the run
    /// home is free, so the supply can never strand the ship out there.
    public class Transit { public bool toOutpost; public float t; public bool moved; }
    public Transit transit;
    public const float TRANSIT_DUR = 7f, TRANSIT_MOVE_AT = 3.2f;

    public Game game;
    public Belt belt;
    public CargoShip carrier;
    public Camera cam;
    Quaternion _camQ = Quaternion.identity;
    LineRenderer _laser;
    Vector3 _prevPos;
    float _nearT;
    public List<int> nearRocks = new List<int>();

    public Vector3 TruePos { get { return transform.position + game.worldOffset; } }
    public Vector3 Forward { get { return transform.forward; } }
    public float Speed { get { return vel.magnitude; } }
    public bool InCinematic { get { return cut != null || warp != null || transit != null; } }

    public static Vector3 HoldFwd()
    {
        var d = Data.HOLD_DIR;
        return new Vector3(d.x, 0f, d.z).normalized;
    }

    public static Vector3 HoldSide()
    {
        return Vector3.Cross(HoldFwd(), Vector3.up);
    }

    public Transform model;
    public Transform focus;   // the mining dish beam origin on the model
    public Light torch;
    public bool torchOn = true;   // F in flight; not saved, as in the browser

    // ---- the Q lock (the HTML's lock / hover / lockType / lockDist): Q locks whatever the mouse is over, switches to a
    // different hovered target, or releases; the ship steers itself to keep the lock on the nose ray until released
    public const float LOCK_RANGE = 100000f;   // a lock holds out to this distance (well beyond laser reach: it is for navigating to things too)
    public string lockKind = "";               // "", "rock" or "station" (the cargo ship)
    public int lockRock = -1;
    public float lockDist;
    public class HoverInfo { public string kind; public int rock = -1; public Raiders.Raider raider; public float dist; public string name; }
    public Raiders.Raider lockRaider;
    // the autocannon (combat): the raider under the nose (or the locked one within the cone), the shot timer
    public Raiders.Raider raiderTarget;
    public bool gunFiring;
    // the autocannon's heat: 0..1, full after GUN_HEAT_TIME of continuous fire, then a lockout until it cools below
    // GUN_COOL_TO; it cools from full in GUN_COOL_TIME
    public float gunHeat;
    public bool gunOverheated;
    public const float GUN_HEAT_TIME = 5f, GUN_COOL_TIME = 4f, GUN_COOL_TO = 0.4f;
    public Vector3 aimDir = Vector3.forward;   // where the gun points: down the mouse ray, within the forward half
    public string weapon = "laser";   // 1, 2, 3 and the wheel: "laser" cuts rock, "gun" is the autocannon, "rocket" the seekers
    float _gunCd, _gunWarnT, _rocketWarnT;
    public float rocketCd;            // the seeker tube's reload, seconds left
    // the flares (2026-09-19, the user's countermeasure to the outpost's seekers): B drops a burning decoy the rockets go
    // for instead; FLARES aboard, restocked on the pad (State.flares), one every FLARE_CD
    public const int FLARES = 4;
    public const float FLARE_CD = 1.5f;
    public float flareCd;
    public static string WeaponName(string w) { return w == "gun" ? "Autocannon" : w == "rocket" ? "Seeker rockets" : "Mining laser"; }
    public HoverInfo hover;                     // what the mouse is over (refreshed at 10 Hz, and afresh on Q)
    int _hoverFrame;

    // ---- recovery, in place of the browser's tow tug (the user's call for the Unity port): a hull breach disables the
    // ship on the spot, and T with a dry tank, or the breach itself, brings the ship straight back to the cargo ship's
    // pad behind a short fade, for the tug's fee (15% of credits), a hull patch to 35% and a tank topped to 30%
    public class Recovery
    {
        public string reason; public float t; public bool done;
        // the death animation on a breach: its kind, how long it runs before the fade (at) and the whole (dur)
        public string kind = ""; public float at = RECOVER_AT, dur = RECOVER_DUR;
        public Vector3 axis = Vector3.up; public float spin, flameT, smokeT, sparkT, popT, arcT, ventT;
    }
    public Recovery recovery;
    public bool disabled;
    bool _lowHullWarned;
    int _fuelStage;   // Vega's fuel warnings given so far on this tank: 1 at 50%, 2 at 25%, 3 at 10%; drops back as the tank refills
    public const float RECOVER_DUR = 3.2f;
    public const float RECOVER_AT = 1.6f;
    public bool CanFly { get { return !disabled && recovery == null; } }

    // free look (the browser's lookYaw / lookPitch): hold the right mouse button to swing the camera without turning
    // the ship; it eases back once the button is released
    public float lookYaw, lookPitch;
    // the camera feel: this frame's control deflections (for the swing and the bank) and the eased camera state
    public const float FOV = 62f;
    // ---- the cockpit view (2026-09-20, the user's): P puts the camera in the cockpit, rigid to the hull, with the free look
    // still yours; the hull is culled from the camera (its parts are put on HULL_LAYER) and a simple canopy frame and dash
    // on COCKPIT_LAYER, children of the ship at the cockpit point, are drawn only then. State.cockpitView remembers it
    public const int HULL_LAYER = 9, COCKPIT_LAYER = 10;
    public const float COCKPIT_FOV = 52f;      // 72 (the handoff's reference lens) until 2026-09-21, 60 for a day; 2026-09-22, the user's: "zoom in so there is no space between the screens and the bottom of the screen": the dash screens' lower edge sits a hair above the frame's (50 clipped the fuel row)
    public const float COCKPIT_TILT = 4f;      // 4 down (2026-09-23, the user asked to see the buttons under the screens; level since 2026-09-22, 4 for a day before that); the crosshair, drawn where the nose points, rides above the centre with it
    public const float COCKPIT_RUMBLE = 0f;    // no burner rumble in the cockpit (2026-09-23, the user asked for a clear display on the burner: even 6% of the chase camera moved the screens, a few units off, by twenty pixels a frame)
    public const float COCKPIT_HIT = 0.35f;    // the hit shake in the cockpit (2026-09-22): a real kick, unlike the rumble
    public static readonly Vector3 COCKPIT = new Vector3(0f, 4.5f, 5f) * Data.SHIP_SCALE;   // the pilot's eye in the ship's frame
    public bool Cockpit { get { return State.cockpitView; } }
    Transform _cockpitFrame;
    int _baseMask = -1;
    bool _cockpitCulled;
    int _layerFrame;
    float _ctlYaw, _ctlPitch, _ctlRoll;
    float _fov = FOV;
    public float camYaw, camPitch, camRoll;   // the eased control deflections the camera swing uses (the HUD reads them too)
    float _lockT;      // seconds since the lock was set: the lock steering eases its authority in over the first 0.4 s
    bool _autoSteer;   // the lock is steering this frame: the camera swing takes only a quarter of that deflection
    public float burnK;      // the afterburner's intensity, eased: in over a third of a second, out over half
    float _burnKick, _jetT;  // the kick at ignition (decays), the jet puff timer
    public bool rdown;

    // the beam's heat effect (the browser's heatFx): the spot on the stone takes 30 s to reach white heat and cools off
    // over 10 s; it glows, lights the rock and throws sparks
    public float spotHeat;
    int _spotKey = -1;
    float _burnT;
    Vector3 _spotPos;   // true
    // ---- the weak spot (2026-09-19, the user's mining minigame): a glowing seam on the rock under the beam. The beam on
    // it cuts at WS_MULT; held on it for WS_HOLD it cracks, a burst of WS_BURST of the rock's full health, and the seam
    // moves; left alone it moves anyway after WS_MOVE. It sits on the side facing the ship, 12 to 50 degrees off the
    // line to it, so it is reachable without going round the rock
    public const float WS_HOLD = 1.1f;
    public const float WS_MOVE = 5f;
    public const float WS_MULT = 2.5f;
    public const float WS_BURST = 0.12f;
    public int wsRock = -1;
    public Vector3 wsLocal;   // from the rock's centre, world axes (a belt rock does not spin)
    public float wsR, wsT, wsCharge;
    public bool wsHit;        // the beam was on it this frame
    public int wsCracks;      // cracked so far, for the log
    Transform _wsShell, _wsCore;
    Material _wsShellMat, _wsCoreMat;
    Transform _spotGlow;
    Material _spotMat;
    Light _spotLight;

    // the mining dish's rig in Astra's model (mining_dish_yaw / mining_dish_pitch, the focus lens and six rim emitters):
    // it swings onto the beam's target and settles forward when idle; the emitters glow, pulse and flicker (animateDish)
    Transform _dishYaw, _dishPitch;
    Vector3 _dishMount = new Vector3(0f, -3.4f, 7f);
    float _dishYawSign = 1f, _dishPitchSign = 1f;
    public float aimYaw, aimPitch = 0.05f;
    public bool aimed;
    readonly List<Material> _rimMats = new List<Material>();
    readonly List<Transform> _rimBeams = new List<Transform>();
    Material _beamRimMat, _focusMat;
    Transform _focusGlow;

    /// The laser's origin in true coordinates: the dish focus on the model.
    public Vector3 LaserOrigin()
    {
        return DishFocusScene() + game.worldOffset;
    }

    public void Build()
    {
        BuildLaser();
        BuildTorch();
        // Astra's player ship: nose along +Z as imported (glTFast mirrors X, which leaves the nose where Unity wants it),
        // scaled by SHIP_SCALE; its named nodes carry the engines, the nav lights and the dish rig
        var prefab = Resources.Load<GameObject>("Models/player_ship");
        if (prefab != null)
        {
            var go = Object.Instantiate(prefab, transform);
            go.name = "Model";
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one * Data.SHIP_SCALE;
            model = go.transform;
            focus = FindDeep(model, "focus");
            foreach (var n in new[] { "engine_l", "engine_r" })
            {
                var a = FindDeep(model, n);
                if (a == null) continue;
                var lg = new GameObject("EngineGlow");
                lg.transform.SetParent(a, false);
                var l = lg.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = Data.Hex("#5ed3f0");
                l.intensity = 0f;
                l.range = 140f;
                l.shadows = LightShadows.None;
                _engineLights.Add(l);
                if (_exhaustMat == null) _exhaustMat = SoftMaterial(new Color(0.37f, 0.83f, 0.94f, 0.15f));
                _exhausts.Add(GlowQuad(a, new Vector3(0f, 0f, -0.25f), 5f, _exhaustMat, "Exhaust"));
            }
            foreach (var pair in new[] { new object[] { "nav_l", "#ff5a5a" }, new object[] { "nav_r", "#6bd69a" } })
            {
                var a = FindDeep(model, (string)pair[0]);
                if (a == null) continue;
                var c = Data.Hex((string)pair[1]);
                c.a = 0.85f;
                _navLights.Add(GlowQuad(a, Vector3.zero, 0.9f, SoftMaterial(c), "NavLight").gameObject);
            }
            BuildDishFx();
            BuildPulseFx();
            LoadVariants();
            Debug.Log("ship: model loaded, focus " + (focus != null ? "found" : "missing") + " · dish rig " + (_dishPitch != null ? "found" : "missing") + " · rim emitters " + _rimMats.Count);
            return;
        }
        BuildPlaceholder();
    }

    readonly List<Light> _engineLights = new List<Light>();
    // the fitting variants (laser barrel, cargo pod, engine nacelle, scanner dish, three tiers each): the tier-1 set
    // comes with the model's main scene; the rest live in its second glTF scene, which the editor importer leaves out,
    // so they are read from the GLB in StreamingAssets at run time and shown by refit level as the browser's assembler does
    readonly Dictionary<string, GameObject> _variants = new Dictionary<string, GameObject>();
    static readonly string[] VARIANT_PREFIXES = { "cargo_pod", "engine_nacelle", "scanner_dish", "wings", "laser_barrel" };
    public string variantsState = "pending";

    static string VariantKind(string name)
    {
        foreach (var p in VARIANT_PREFIXES) if (name.StartsWith(p + "_")) return p;
        return null;
    }

    void CollectVariants(Transform t)
    {
        for (int i = 0; i < t.childCount; i++)
        {
            var c = t.GetChild(i);
            if (VariantKind(c.name) != null) _variants[c.name] = c.gameObject;
            CollectVariants(c);
        }
    }

    /// The alternatives from the GLB's second scene, brought in at run time: laser barrels ride the dish's pitch group,
    /// everything else sits on the hull; all hidden until ConfigureModel picks the tiers.
    async void LoadVariants()
    {
        CollectVariants(model);
        ConfigureModel();
        try
        {
            string path = System.IO.Path.Combine(Application.streamingAssetsPath, "player_ship.glb");
            if (!System.IO.File.Exists(path)) { variantsState = "no glb"; return; }
            var bytes = System.IO.File.ReadAllBytes(path);
            var gltf = new GLTFast.GltfImport();
            bool ok = await gltf.Load(bytes);
            if (!ok || this == null || model == null) { variantsState = "load failed"; return; }
            var holder = new GameObject("Variants");
            holder.transform.SetParent(model, false);
            ok = await gltf.InstantiateSceneAsync(holder.transform, 1);
            if (!ok || this == null || model == null) { variantsState = "scene 2 failed"; return; }
            var found = new List<Transform>();
            foreach (var mr in holder.GetComponentsInChildren<MeshRenderer>(true))
            {
                var t = mr.transform;
                if (VariantKind(t.name) == null) continue;
                found.Add(t);
            }
            int added = 0;
            foreach (var t in found)
            {
                if (_variants.ContainsKey(t.name)) continue;
                var parent = VariantKind(t.name) == "laser_barrel" && _dishPitch != null ? _dishPitch : model;
                t.SetParent(parent, true);   // the pose in the model's frame is kept
                t.gameObject.SetActive(false);
                _variants[t.name] = t.gameObject;
                added++;
            }
            variantsState = "loaded " + added + " from scene 2";
            ConfigureModel();
        }
        catch (System.Exception e)
        {
            variantsState = "error " + e.Message;
            Debug.LogWarning("ship: variants " + e.Message);
        }
    }

    /// playerVisualTier / configure: each fitting shows the tier its refit level has reached (1 to 3); the wings stay delta.
    public void ConfigureModel()
    {
        if (_variants.Count == 0) return;
        var tiers = new Dictionary<string, int>();
        foreach (var pair in new[] { new[] { "laser", "laser_barrel" }, new[] { "cargo", "cargo_pod" }, new[] { "engine", "engine_nacelle" }, new[] { "scanner", "scanner_dish" } })
        {
            int levels = Data.UPGRADES[pair[0]].levels.Length;
            tiers[pair[1]] = levels > 1 ? 1 + Mathf.RoundToInt(2f * State.up[pair[0]] / (levels - 1)) : 1;   // a one-level refit (the engines since 2026-09-22) is tier 1: the old form divided by zero and hid the nacelles
        }
        foreach (var kv in _variants)
        {
            string kind = VariantKind(kv.Key);
            bool shown = kind == "wings" ? kv.Key == "wings_delta" : (tiers.ContainsKey(kind) && kv.Key == kind + "_" + tiers[kind]);
            if (kv.Value.activeSelf != shown) kv.Value.SetActive(shown);
        }
    }

    public string VariantReport()
    {
        var shown = new List<string>();
        foreach (var kv in _variants) if (kv.Value.activeSelf) shown.Add(kv.Key);
        shown.Sort();
        return string.Join(", ", shown.ToArray()) + " · " + variantsState;
    }
    // the engines' exhaust glows, the navigation lights (exhausts / navLights) and the radar pulse you can see
    readonly List<Transform> _exhausts = new List<Transform>();
    readonly List<GameObject> _navLights = new List<GameObject>();
    Material _exhaustMat;
    Transform _pulseSphere, _pulseFlash;
    Material _pulseSphereMat, _pulseFlashMat;
    float _pulseT = -1f, _pulseRange;
    Vector3 _pulseOrigin;   // true

    /// A soft radial glow texture for the sprites (the browser's texSoft / exhaustTex).
    static Texture2D _soft;
    public static Texture2D SoftTexture()
    {
        if (_soft != null) return _soft;
        _soft = new Texture2D(64, 64, TextureFormat.RGBA32, false);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                float d = new Vector2(x - 31.5f, y - 31.5f).magnitude / 32f;
                float a = Mathf.Clamp01(1f - d);
                a = a * a * (3f - 2f * a);
                _soft.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        }
        _soft.wrapMode = TextureWrapMode.Clamp;
        _soft.Apply();
        return _soft;
    }

    /// A billboard quad with a soft additive glow, parented under a model node.
    public static Transform GlowQuad(Transform parent, Vector3 localPos, float size, Material mat, string name)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localScale = Vector3.one * size;
        go.AddComponent<MeshFilter>().sharedMesh = MeshUtil.Quad(1f, 1f, 1f, 1f);
        var mr = go.AddComponent<MeshRenderer>();
        mr.sharedMaterial = mat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        go.AddComponent<FaceCamera>();
        return go.transform;
    }

    public static Material SoftMaterial(Color c)
    {
        var m = new Material(Game.Sh("BeltRunner/Field"));
        m.mainTexture = SoftTexture();
        m.SetColor("_Color", c);
        return m;
    }

    /// The radar pulse you can see (2026-09-18, the user's: the old flat ring, the size of the scanner range, read as a
    /// line across the view from the chase camera, which sits in its plane). Now: a flash at the ship on the ping, a
    /// soft fresnel shell growing to scanner range, and the pulse itself on the rocks, a band sweeping over every rock
    /// at the pulse's radius with a fading wash behind it (Scan in RockTorch.cginc, from the globals TickPulse sets).
    void BuildPulseFx()
    {
        var sg = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(sg.GetComponent<Collider>());
        sg.name = "PulseSphere";
        _pulseSphereMat = new Material(Game.Sh("BeltRunner/Pulse"));
        _pulseSphereMat.SetColor("_Color", new Color(0.37f, 0.83f, 0.94f, 0.3f));
        var smr = sg.GetComponent<MeshRenderer>();
        smr.sharedMaterial = _pulseSphereMat;
        smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _pulseSphere = sg.transform;
        sg.SetActive(false);
        var fg = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(fg.GetComponent<Collider>());
        fg.name = "PulseFlash";
        _pulseFlashMat = new Material(Game.Sh("BeltRunner/Spark"));
        _pulseFlashMat.SetColor("_Color", new Color(0.56f, 0.91f, 1f, 0.8f));
        var fmr = fg.GetComponent<MeshRenderer>();
        fmr.sharedMaterial = _pulseFlashMat;
        fmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _pulseFlash = fg.transform;
        fg.SetActive(false);
        BuildWeakSpot();
        BuildCockpit();
    }

    // ---- the weak spot
    /// The seam's marker: a soft cyan rim shell (the pulse's shader) round a bright core, both sitting on the rock's surface.
    void BuildWeakSpot()
    {
        var sg = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(sg.GetComponent<Collider>());
        sg.name = "WeakSpotShell";
        _wsShellMat = new Material(Game.Sh("BeltRunner/Pulse"));
        _wsShellMat.SetColor("_Color", new Color(0.5f, 0.95f, 1f, 0.6f));
        _wsShellMat.SetFloat("_Rim", 2f);
        var smr = sg.GetComponent<MeshRenderer>();
        smr.sharedMaterial = _wsShellMat;
        smr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _wsShell = sg.transform;
        sg.SetActive(false);
        var cg = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(cg.GetComponent<Collider>());
        cg.name = "WeakSpotCore";
        _wsCoreMat = new Material(Game.Sh("BeltRunner/Spark"));
        _wsCoreMat.SetColor("_Color", new Color(0.7f, 0.97f, 1f, 0.9f));
        var cmr = cg.GetComponent<MeshRenderer>();
        cmr.sharedMaterial = _wsCoreMat;
        cmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _wsCore = cg.transform;
        cg.SetActive(false);
    }

    /// A fresh seam on rock `i`: on the side facing the ship, 12 to 50 degrees off the line to it, on the 0.85 sphere the
    /// beam's end is computed on, so the two compare directly. The seam is a fifth of the radius across, 6 u at least.
    void PlaceWeakSpot(int i)
    {
        wsRock = i;
        wsT = 0f;
        wsCharge = 0f;
        wsHit = false;
        float r = belt.radius[i];
        var n = (LaserOrigin() - belt.RockPos(i)).normalized;
        var ax = Mathf.Abs(n.x) < 0.9f ? Vector3.right : Vector3.up;
        var t1 = Vector3.Cross(n, ax).normalized;
        var t2 = Vector3.Cross(n, t1);
        float ang = Random.Range(12f, 50f) * Mathf.Deg2Rad, ph = Random.value * Mathf.PI * 2f;
        var dir = (n * Mathf.Cos(ang) + (t1 * Mathf.Cos(ph) + t2 * Mathf.Sin(ph)) * Mathf.Sin(ang)).normalized;
        wsLocal = dir * r * 0.85f;
        wsR = Mathf.Max(6f, r * 0.2f);
    }

    void ClearWeakSpot()
    {
        wsRock = -1;
        wsCharge = 0f;
        wsHit = false;
        if (_wsShell != null) { _wsShell.gameObject.SetActive(false); _wsCore.gameObject.SetActive(false); }
    }

    /// The beam has been held on the seam for WS_HOLD: the crack. A burst of damage, a scorch, sparks in the seam's
    /// colour and the beam's, a crack of rock and the hit marker, and the seam moves on.
    void CrackWeakSpot()
    {
        int i = wsRock;
        var at = belt.RockPos(i) + wsLocal;
        belt.Damage(i, belt.hpMax[i] * WS_BURST);
        belt.Scorch(i, at, wsR * 1.5f);
        if (game.sparks != null)
        {
            var v = belt.RockVel(i);
            game.sparks.Burst(at, 90, 140f + wsR * 2f, new Color(0.7f, 0.97f, 1f), 1.3f, v);
            game.sparks.Burst(at, 50, 80f, Data.Hex("#ffb060"), 1.6f, v);
        }
        spotHeat = Mathf.Min(1f, spotHeat + 0.2f);
        Audio.Play("rock_break", -9f);
        Audio.Play("hit_marker", -2f);
        wsCracks++;
        PlaceWeakSpot(i);
    }

    /// Runs after TickLaser each frame: the seam's life (it moves on after WS_MOVE, its charge drains when the beam is off
    /// it), when it is dropped (the ship docked or the rock gone, or the beam off the rock with the rock beyond a reach and
    /// a half, so a slip off the rock while chasing the seam does not lose it), and the marker.
    void TickWeakSpot(float dt)
    {
        if (_wsShell == null) return;
        if (wsRock >= 0 && (docked || !CanFly || wsRock >= belt.count || !belt.alive[wsRock])) ClearWeakSpot();
        if (wsRock >= 0 && target != wsRock)
        {
            float d = (belt.RockPos(wsRock) - LaserOrigin()).magnitude - belt.radius[wsRock];
            if (d > State.Stat("range").reach * 1.5f) ClearWeakSpot();
        }
        bool show = wsRock >= 0 && weapon == "laser" && cut == null;
        if (_wsShell.gameObject.activeSelf != show) { _wsShell.gameObject.SetActive(show); _wsCore.gameObject.SetActive(show); }
        if (!show) { wsHit = false; return; }
        wsT += dt;
        if (!wsHit) wsCharge = Mathf.Max(0f, wsCharge - dt / 0.5f);
        if (wsT > WS_MOVE) PlaceWeakSpot(wsRock);
        float t = Time.time;
        var at = belt.RockPos(wsRock) + wsLocal - game.worldOffset;
        float pulse = 1f + 0.12f * Mathf.Sin(t * 7f);
        float shrink = 1f - 0.45f * wsCharge;   // the shell closes in as the charge builds
        _wsShell.position = at;
        _wsShell.localScale = Vector3.one * wsR * 2f * pulse * shrink;
        _wsCore.position = at;
        _wsCore.localScale = Vector3.one * wsR * (0.7f + 0.5f * wsCharge) * (wsHit ? 1.1f + 0.2f * Random.value : 1f);
        var col = wsHit ? Color.Lerp(new Color(0.7f, 0.97f, 1f), Color.white, wsCharge) : new Color(0.5f, 0.95f, 1f);
        _wsShellMat.SetColor("_Color", new Color(col.r, col.g, col.b, wsHit ? 0.9f : 0.5f + 0.2f * Mathf.Sin(t * 7f)));
        _wsCoreMat.SetColor("_Color", new Color(col.r, col.g, col.b, wsHit ? 1f : 0.75f));
        wsHit = false;   // TickLaser sets it again next frame
    }

    void TickPulse(float dt)
    {
        if (_pulseT < 0f) return;
        _pulseT += dt;
        float t = _pulseT;
        if (t >= Data.PULSE_TIME + 0.4f)
        {
            _pulseT = -1f;
            _pulseSphere.gameObject.SetActive(false);
            _pulseFlash.gameObject.SetActive(false);
            Shader.SetGlobalVector("_ScanPos", Vector4.zero);
            return;
        }
        float r = _pulseRange * Mathf.Min(1f, t / Data.PULSE_TIME);
        float f = 1f - Mathf.Min(1f, t / Data.PULSE_TIME);
        var at = _pulseOrigin - game.worldOffset;
        // the shell: a soft rim growing to range, fading as it goes
        _pulseSphere.gameObject.SetActive(true);
        _pulseSphere.position = at;
        _pulseSphere.localScale = Vector3.one * Mathf.Max(1f, r) * 2f;
        _pulseSphereMat.SetColor("_Color", new Color(0.37f, 0.83f, 0.94f, 0.3f * f));
        // the flash at the ship: a bright ball swelling from the dish and gone in a third of a second
        float fl = Mathf.Clamp01(t / 0.35f);
        _pulseFlash.gameObject.SetActive(fl < 1f);
        _pulseFlash.position = transform.position + Forward * 10f * Data.SHIP_SCALE;
        _pulseFlash.localScale = Vector3.one * Mathf.Lerp(12f, 140f, fl);
        _pulseFlashMat.SetColor("_Color", new Color(0.56f, 0.91f, 1f, 0.8f * (1f - fl) * (1f - fl)));
        // the pulse on the rocks (Scan in RockTorch.cginc)
        Shader.SetGlobalVector("_ScanPos", new Vector4(at.x, at.y, at.z, Mathf.Max(1f, r)));
        Shader.SetGlobalFloat("_ScanFade", _pulseRange / Data.PULSE_TIME * 1.5f);   // the wash fades by time behind the front: 1.5 s of its travel
        Shader.SetGlobalVector("_ScanColor", new Vector4(0.37f, 0.83f, 0.94f, 0.9f * (0.35f + 0.65f * f)));   // a glow the stone shows through, not a solid blob
    }

    public bool PulseVisible { get { return _pulseT >= 0f; } }

    /// The exhaust glows swell and brighten with thrust, the navigation lights blink, the engine light comes on under thrust.
    void TickEngineFx()
    {
        if (_exhaustMat != null)
        {
            float ex = thrusting ? 0.35f + 0.6f * throttle + Random.value * 0.1f : 0.15f;
            float es = thrusting ? (afterburning ? 30f : 5f + 9f * throttle) + Random.value * (afterburning ? 10f : 4f) : 5f;
            // on the burner the glow goes white-blue and flickers hard
            _exhaustMat.SetColor("_Color", afterburning ? new Color(0.78f, 0.9f, 1f, 0.7f + Random.value * 0.3f) : new Color(0.37f, 0.83f, 0.94f, ex));
            foreach (var q in _exhausts) q.localScale = Vector3.one * es;
            // the plume: puffs of pale jet streaming off every engine while the burner is lit
            if (afterburning && game.explosions != null)
            {
                _jetT -= Time.deltaTime;
                while (_jetT <= 0f)
                {
                    _jetT += 0.025f;
                    foreach (var q in _exhausts)
                    {
                        var p = q.position + game.worldOffset - Forward * Random.Range(2f, 9f) + Random.insideUnitSphere * 1.5f;
                        game.explosions.Jet(p, vel - Forward * Random.Range(160f, 260f) + Random.insideUnitSphere * 12f);
                    }
                }
            }
        }
        bool blink = Mathf.Repeat(State.time, 1.2f) < 0.12f;
        foreach (var l in _navLights) if (l.activeSelf != blink) l.SetActive(blink);
        foreach (var l in _engineLights) l.intensity = thrusting ? (afterburning ? 2.5f : 1.2f) : 0f;
    }

    public static Transform FindDeep(Transform t, string name)
    {
        if (t.name == name) return t;
        for (int i = 0; i < t.childCount; i++)
        {
            var r = FindDeep(t.GetChild(i), name);
            if (r != null) return r;
        }
        return null;
    }

    /// The flashlight: the HTML torch (SpotLight 0xfff1d6, 14000 cd, reach 7000, half-angle pi/8, decay 1), on by default,
    /// just below the nose and aimed a touch down. Unity spot falloff is not 1/d, so the range and intensity are chosen
    /// to light a rock at a few hundred units about as the browser does. The rocks never see this light (they are drawn
    /// by DrawMeshInstanced with the belt's mesh bounds, which Unity's per-object lighting cannot cope with): they take
    /// the torch in their shader, from the globals Tick sets, with the browser's numbers.
    void BuildTorch()
    {
        var go = new GameObject("Torch");
        go.transform.SetParent(transform, false);
        go.transform.localPosition = new Vector3(0f, -1.5f, 21f) * Data.SHIP_SCALE;
        go.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, -4.5f, 2000f).normalized, Vector3.up);
        torch = go.AddComponent<Light>();
        torch.type = LightType.Spot;
        torch.color = Data.Hex("#fff1d6");
        torch.intensity = TORCH_CD * Lighting.UNITY_PER_BROWSER / TORCH_HULL_AT;   // about 8: the rock beam's strength at TORCH_HULL_AT (2026-09-18, the user's: at 40, set on the 15th chasing the rocks, it blew the cargo ship's hull out; it was 6 before that)
        torch.range = 5000f;
        torch.spotAngle = 50f;
        torch.innerSpotAngle = 30f;
        torch.shadows = LightShadows.None;
    }

    public void ToggleTorch()
    {
        torchOn = !torchOn;
        game.Toast(torchOn ? "Flashlight on" : "Flashlight off", false);
    }

    /// The rig nodes, a glow at each rim emitter, six thin beams from the rims to the focus (shown while the beam
    /// cuts) and a glow at the focus, all under the pitch node so they ride the dish.
    void BuildDishFx()
    {
        _dishYaw = FindDeep(model, "mining_dish_yaw");
        _dishPitch = FindDeep(model, "mining_dish_pitch");
        var mount = FindDeep(model, "dish_mount");
        if (mount != null) _dishMount = model.InverseTransformPoint(mount.position);
        else if (_dishYaw != null) _dishMount = model.InverseTransformPoint(_dishYaw.position);
        if (_dishPitch == null) return;
        CalibrateDish();
        var sparkSh = Game.Sh("BeltRunner/Spark");
        _beamRimMat = new Material(sparkSh);
        _beamRimMat.SetColor("_Color", new Color(1f, 0.77f, 0.4f, 0.8f));
        _focusMat = new Material(sparkSh);
        _focusMat.SetColor("_Color", new Color(1f, 0.77f, 0.4f, 0.1f));
        // the model's focus and rim empties import at the origin (their positions are baked away), so the emitters sit
        // on a ring round the dish bowl (2.6 across, 0.7 ahead of the pitch pivot) and the focus a little way ahead of it
        var fp = FOCUS_LOCAL;
        for (int k = 0; k < 6; k++)
        {
            float a = k * Mathf.PI * 2f / 6f;
            var rp = new Vector3(Mathf.Cos(a) * 1.15f, Mathf.Sin(a) * 1.15f, 1.15f);
            var g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Object.Destroy(g.GetComponent<Collider>());
            g.name = "RimGlow" + k;
            g.transform.SetParent(_dishPitch, false);
            g.transform.localPosition = rp;
            g.transform.localScale = Vector3.one * 0.44f;
            var rm = new Material(sparkSh);
            rm.SetColor("_Color", new Color(0.56f, 0.91f, 1f, 0.12f));
            var mr = g.GetComponent<MeshRenderer>();
            mr.sharedMaterial = rm;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _rimMats.Add(rm);
            var d = fp - rp;
            var beam = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.Destroy(beam.GetComponent<Collider>());
            beam.name = "RimBeam" + k;
            beam.transform.SetParent(_dishPitch, false);
            beam.transform.localPosition = (rp + fp) * 0.5f;
            beam.transform.localRotation = Quaternion.LookRotation(d.normalized, Mathf.Abs(d.normalized.y) < 0.98f ? Vector3.up : Vector3.right) * Quaternion.AngleAxis(90f, Vector3.right);
            beam.transform.localScale = new Vector3(0.05f, d.magnitude * 0.5f, 0.05f);
            var bmr = beam.GetComponent<MeshRenderer>();
            bmr.sharedMaterial = _beamRimMat;
            bmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            beam.SetActive(false);
            _rimBeams.Add(beam.transform);
        }
        var fg = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.Destroy(fg.GetComponent<Collider>());
        fg.name = "FocusGlow";
        fg.transform.SetParent(_dishPitch, false);
        fg.transform.localPosition = fp;
        fg.transform.localScale = Vector3.one * 0.9f;
        var fmr = fg.GetComponent<MeshRenderer>();
        fmr.sharedMaterial = _focusMat;
        fmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _focusGlow = fg.transform;
    }

    static readonly Vector3 FOCUS_LOCAL = new Vector3(0f, 0f, 2.4f);   // the focus lens, in the pitch node's frame

    /// Where the beam starts, in scene coordinates: the focus ahead of the dish when the rig is there.
    public Vector3 DishFocusScene()
    {
        if (_dishPitch != null) return _dishPitch.TransformPoint(FOCUS_LOCAL);
        return focus != null ? focus.position : transform.position + Forward * 20f + transform.up * -1.5f * Data.SHIP_SCALE;
    }

    /// The rig's yaw and pitch signs are found by trial: a point ahead, right and up in the model's frame is aimed at
    /// with every sign pair, and the pair that turns the dish axis (the pitch node's +Z) closest to it wins (glTFast
    /// mirrors the model's X on import).
    void CalibrateDish()
    {
        if (_dishYaw == null || _dishPitch == null) return;
        var yq = _dishYaw.localRotation;
        var pq = _dishPitch.localRotation;
        var probe = model.TransformPoint(_dishMount + new Vector3(40f, 25f, 100f));
        float bestErr = float.PositiveInfinity; float by = 1f, bp = 1f;
        foreach (float ys in new[] { 1f, -1f })
        {
            foreach (float ps in new[] { 1f, -1f })
            {
                _dishYawSign = ys;
                _dishPitchSign = ps;
                float yaw, pitch;
                DishAngles(probe, out yaw, out pitch);
                ApplyDish(yaw, pitch);
                float err = Vector3.Angle(_dishPitch.TransformDirection(Vector3.forward), probe - _dishPitch.position);
                if (err < bestErr) { bestErr = err; by = ys; bp = ps; }
            }
        }
        _dishYawSign = by;
        _dishPitchSign = bp;
        _dishYaw.localRotation = yq;
        _dishPitch.localRotation = pq;
        Debug.Log("ship: dish rig calibrated · yaw sign " + by + " pitch sign " + bp + " · error " + bestErr.ToString("0.0") + " deg");
    }

    /// The yaw and pitch (in the model's frame, from the dish mount) that would put the focus on a scene point.
    void DishAngles(Vector3 sceneP, out float yaw, out float pitch)
    {
        var L = model.InverseTransformPoint(sceneP) - _dishMount;
        yaw = Mathf.Atan2(L.x, L.z);
        pitch = Mathf.Atan2(L.y, Mathf.Sqrt(L.x * L.x + L.z * L.z));
    }

    void ApplyDish(float yaw, float pitch)
    {
        _dishYaw.localRotation = Quaternion.AngleAxis(_dishYawSign * yaw * Mathf.Rad2Deg, Vector3.up);
        _dishPitch.localRotation = Quaternion.AngleAxis(_dishPitchSign * pitch * Mathf.Rad2Deg, Vector3.right);
    }

    /// How far the dish axis is off the line to the aim point right now, in degrees (for the smoke run).
    public float DishRigError()
    {
        if (_dishPitch == null || target < 0 || target >= belt.count) return 0f;
        var aim = belt.RockPos(target) - game.worldOffset;
        return Vector3.Angle(_dishPitch.TransformDirection(Vector3.forward), aim - _dishPitch.position);
    }

    /// The dish swings onto whatever the beam is going to (fast, a few radians a second) and settles forward when
    /// idle; it only covers the forward half, 90 degrees either side of the nose.
    void TickDish(float dt)
    {
        if (_dishYaw == null || _dishPitch == null) return;
        bool gunAim = weapon != "laser" && !docked;
        bool hasAim = gunAim || (target >= 0 && target < belt.count && !docked) || (raiderTarget != null && !docked);
        float wantYaw = 0f, wantPitch = 0.05f;
        if (gunAim) DishAngles(LaserOrigin() + aimDir * 400f - game.worldOffset, out wantYaw, out wantPitch);
        else if (hasAim) DishAngles((target >= 0 ? belt.RockPos(target) : raiderTarget.pos) - game.worldOffset, out wantYaw, out wantPitch);
        bool inArc = Mathf.Abs(wantYaw) <= Mathf.PI * 0.5f;
        wantYaw = Mathf.Clamp(wantYaw, -Mathf.PI * 0.5f, Mathf.PI * 0.5f);
        wantPitch = Mathf.Clamp(wantPitch, -0.7f, 1.3f);
        float rate = 3.5f * dt;
        aimYaw += Mathf.Clamp(wantYaw - aimYaw, -rate, rate);
        aimPitch += Mathf.Clamp(wantPitch - aimPitch, -rate, rate);
        aimed = hasAim && inArc && Mathf.Abs(wantYaw - aimYaw) < 0.05f && Mathf.Abs(wantPitch - aimPitch) < 0.05f;
        ApplyDish(aimYaw, aimPitch);
        if (_rimMats.Count == 0) return;
        float t = State.time;
        bool aiming = !firing && hasAim;
        float ra = laserOn || gunFiring ? 0.7f + Random.value * 0.3f : (aiming ? 0.3f + 0.25f * Mathf.Sin(t * 9f) : 0.12f);
        foreach (var m in _rimMats) m.SetColor("_Color", new Color(0.56f, 0.91f, 1f, ra));
        _focusMat.SetColor("_Color", new Color(1f, 0.77f, 0.4f, laserOn ? 0.85f + Random.value * 0.15f : (aiming ? 0.2f + 0.15f * Mathf.Sin(t * 9f) : 0.1f)));
        if (_focusGlow != null) _focusGlow.localScale = Vector3.one * (laserOn ? 1.4f : 0.9f);
        _beamRimMat.SetColor("_Color", new Color(1f, 0.77f, 0.4f, 0.6f + Random.value * 0.35f));
        foreach (var b in _rimBeams) if (b.gameObject.activeSelf != laserOn) b.gameObject.SetActive(laserOn);
    }

    void BuildLaser()
    {
        var lg = new GameObject("Laser");
        lg.transform.SetParent(transform, false);
        _laser = lg.AddComponent<LineRenderer>();
        _laser.useWorldSpace = true;
        _laser.positionCount = 2;
        _laser.startWidth = 2.2f;
        _laser.endWidth = 1.2f;
        var lm = new Material(Game.Sh("Sprites/Default"));
        lm.color = new Color(1f, 0.62f, 0.2f, 0.95f);
        _laser.material = lm;
        _laser.startColor = new Color(1f, 0.7f, 0.25f);
        _laser.endColor = new Color(1f, 0.45f, 0.1f);
        _laser.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _laser.enabled = false;
    }

    void BuildPlaceholder()
    {
        // a placeholder hull when the model is missing: a stretched body, two wings, an engine block
        var s = Data.SHIP_SCALE;
        var hull = new Material(Game.Sh("Standard"));
        hull.color = new Color(0.78f, 0.8f, 0.84f);
        hull.SetFloat("_Metallic", 0.6f);
        hull.SetFloat("_Glossiness", 0.55f);
        Part(PrimitiveType.Capsule, new Vector3(0f, 0f, 2f) * s, new Vector3(6f, 15f, 4f) * s, Quaternion.Euler(90f, 0f, 0f), hull);   // the capsule is 2 long on its Y axis, laid along the nose
        Part(PrimitiveType.Cube, new Vector3(0f, -0.5f, -4f) * s, new Vector3(34f, 0.8f, 9f) * s, Quaternion.identity, hull);
        Part(PrimitiveType.Cube, new Vector3(0f, 2.5f, -9f) * s, new Vector3(3f, 6f, 5f) * s, Quaternion.identity, hull);
        var glow = new Material(Game.Sh("Standard"));
        glow.color = new Color(0.37f, 0.83f, 0.94f);
        glow.EnableKeyword("_EMISSION");
        glow.SetColor("_EmissionColor", new Color(0.37f, 0.83f, 0.94f) * 3f);
        Part(PrimitiveType.Sphere, new Vector3(-3f, 0f, -13f) * s, Vector3.one * 3f * s, Quaternion.identity, glow);
        Part(PrimitiveType.Sphere, new Vector3(3f, 0f, -13f) * s, Vector3.one * 3f * s, Quaternion.identity, glow);
    }

    void Part(PrimitiveType kind, Vector3 at, Vector3 size, Quaternion q, Material m)
    {
        var go = GameObject.CreatePrimitive(kind);
        var col = go.GetComponent<Collider>();
        if (col != null) Object.Destroy(col);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = at;
        go.transform.localRotation = q;
        go.transform.localScale = size;
        go.GetComponent<MeshRenderer>().sharedMaterial = m;
    }

    /// The steering curve: a small dead zone, then a curve that starts gentle and ends at full rate.
    public static float Shape(float v)
    {
        float m = Mathf.Abs(v);
        const float dz = 0.06f;
        if (m < dz) return 0f;
        float t = Mathf.Min(1f, (m - dz) / (1f - dz));
        return Mathf.Sign(v) * t * (0.3f + 0.7f * t);   // bowed hard: gentle near the centre, the full rate at the edge (2026-09-23; 0.65 + 0.35 t on 2026-09-22, 0.4 + 0.6 t before)
    }

    /// A level heading (no roll) with the nose along `d`.
    public static Quaternion LevelHeading(Vector3 d)
    {
        if (d.sqrMagnitude < 1e-6f) d = Vector3.forward;
        return Quaternion.LookRotation(d.normalized, Vector3.up);
    }

    public void Tick(float dt)
    {
        if (torch != null)
        {
            torch.enabled = torchOn && !docked && warp == null;
            // the rocks take the flashlight from these (Torch in Rock.shader), as the browser's SpotLight: a Unity spot
            // light never reaches a rock drawn by DrawMeshInstanced with the belt's mesh bounds (2026-09-16)
            var tp = torch.transform.position; var tf = torch.transform.forward; var tc = torch.color;
            Shader.SetGlobalVector("_TorchPos", new Vector4(tp.x, tp.y, tp.z, torch.enabled ? TORCH_CD * Lighting.UNITY_PER_BROWSER : 0f));
            Shader.SetGlobalVector("_TorchDir", new Vector4(tf.x, tf.y, tf.z, Mathf.Cos(TORCH_HALF)));
            Shader.SetGlobalVector("_TorchColor", new Vector4(tc.r, tc.g, tc.b, TORCH_REACH));
        }
        TickPulse(dt);
        State.TickShield(dt);
        TickFuelWarnings();
        TickEngineFx();
        // passing through a mouth's force field flashes it, under approach control or on your own
        if (carrier != null && !carrier.hold && warp == null)
        {
            var fl = carrier.ToLocalTrue(TruePos);
            if (Mathf.Abs(fl.x) < CargoShip.BAY_X1 + 40f && Mathf.Abs(fl.y) < CargoShip.BAY_Y1 + 40f && Mathf.Abs(Mathf.Abs(fl.z) - CargoShip.BAY_Z_OUT) < 70f) carrier.FlashField(fl.z > 0f ? 1 : -1);
        }
        if (_colonyAt > 0f && Time.time >= _colonyAt) { _colonyAt = -1f; if (docked && hold) Audio.Say("colony_control"); }
        if (warp != null)
        {
            if (Input.GetKeyDown(KeyCode.Space)) warp.skip = true;
            WarpUpdate(dt);
            return;
        }
        if (transit != null)
        {
            TransitUpdate(dt);
            return;
        }
        if (cut != null)
        {
            if (Input.GetKeyDown(KeyCode.Space)) SkipCut();
            CutUpdate(dt);
            return;
        }
        if (recovery != null) RecoveryUpdate(dt);
        if (docked)
        {
            DockUpdate(dt);
            return;
        }
        _nearT += dt;
        if (_nearT > 0.5f)
        {
            _nearT = 0f;
            nearRocks = belt.RocksWithin(TruePos, 12000f);
        }
        hitCd = Mathf.Max(0f, hitCd - dt);
        _prevPos = transform.position;
        Fly(dt);
        CarrierContact();
        if (docked) return;
        RockContact();
        OutpostContact();
        CheckBreach();
        if (!CanFly)
        {
            // systems down: nothing answers, the ship drifts until it is recovered
            laserOn = false;
            firing = false;
            target = -1;
            if (_laser != null) _laser.enabled = false;
            hover = null;
            return;
        }
        if (++_hoverFrame % 6 == 0) hover = HoverPick();
        TickLock();
        TickLaser(dt);
        TickWeakSpot(dt);
        TickDish(dt);
        radarCd = Mathf.Max(0f, radarCd - dt);
        if (Input.GetKeyDown(KeyCode.R)) Radar();
        flareCd = Mathf.Max(0f, flareCd - dt);
        if (Input.GetKeyDown(KeyCode.B)) Flare();
        if (Input.GetKeyDown(KeyCode.P) && game.hud != null && !game.hud.MenuVisible) ToggleCockpit();
        if (Input.GetKeyDown(KeyCode.G)) ToggleOvercharge();
        if (Input.GetKeyDown(KeyCode.F)) ToggleTorch();
        if (Input.GetKeyDown(KeyCode.H)) StartApproach();   // H: E is yaw now
        if (Input.GetKeyDown(KeyCode.Z) || Input.GetMouseButtonDown(2)) ToggleLock();   // Z or the middle mouse button (Q is yaw now)
        if (Input.GetKeyDown(KeyCode.T)) CallRecovery();
    }

    // ---- the Q lock
    /// What the mouse is over (hoverPick): every live rock within 120 km of the camera and the cargo ship are projected to
    /// the screen, and the nearest one whose disc (with a 10 px minimum so distant rocks stay hoverable) contains the
    /// cursor wins. dist is measured from the nose to the surface, in the same units as laser reach.
    public HoverInfo HoverPick()
    {
        if (docked || cut != null || warp != null || !CanFly || game.hud == null || game.hud.InvOpen || game.hud.MapOpen || game.hud.MenuVisible) return null;
        var m = Input.mousePosition;
        if (m.x < 0f || m.y < 0f || m.x > Screen.width || m.y > Screen.height) return null;
        float f = Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * 0.5f);
        var origin = LaserOrigin();
        var camTrue = cam.transform.position + game.worldOffset;
        HoverInfo best = null;
        float bd = float.PositiveInfinity;
        bool combat = InCombat;   // under attack only raiders can be picked and locked
        if (!combat) foreach (int i in belt.RocksNear(camTrue, 120000f))
        {
            var p = belt.RockPos(i);
            float cd = (camTrue - p).magnitude;
            if (cd > 120000f || cd >= bd) continue;
            var sp = cam.WorldToScreenPoint(p - game.worldOffset);
            if (sp.z < 0f) continue;
            float r = belt.radius[i];
            float pr = Mathf.Max(10f, r * (Screen.height * 0.5f) / (cd * f)) * 1.15f;
            float dx = sp.x - m.x, dy = sp.y - m.y;
            if (dx * dx + dy * dy > pr * pr) continue;
            bd = cd;
            best = new HoverInfo { kind = "rock", rock = i, dist = Mathf.Max(0f, (origin - p).magnitude - r), name = belt.RockName(i) };
        }
        if (game.raiders != null)
        {
            // raiders are easy to pick: a generous circle round each (at least 150 px, or 2.5 times its drawn size), the one
            // nearest the mouse on screen wins, and a raider beats any rock under the mouse
            float bestPx = float.PositiveInfinity;
            foreach (var r in game.raiders.raiders)
            {
                if (r.team == 0) continue;   // a wingman is not a target (2026-09-21, the battlefield)
                float cd = (camTrue - r.pos).magnitude;
                if (cd > 120000f) continue;
                var sp = cam.WorldToScreenPoint(r.pos - game.worldOffset);
                if (sp.z < 0f) continue;
                float pr = Mathf.Max(150f, Raiders.RADIUS * (Screen.height * 0.5f) / (cd * f) * 2.5f);
                float dx = sp.x - m.x, dy = sp.y - m.y;
                float px = dx * dx + dy * dy;
                if (px > pr * pr || px >= bestPx) continue;
                bestPx = px;
                bd = 0f;   // nothing else can beat a raider
                best = new HoverInfo { kind = "raider", raider = r, dist = Mathf.Max(0f, (origin - r.pos).magnitude - Raiders.RADIUS), name = "Raider" };
            }
        }
        if (carrier != null && !carrier.hold && !combat)
        {
            var p = carrier.truePos;
            float cd = (camTrue - p).magnitude;
            if (cd < 120000f && cd < bd)
            {
                var sp = cam.WorldToScreenPoint(p - game.worldOffset);
                if (sp.z >= 0f)
                {
                    float pr = Mathf.Max(10f, CargoShip.HALF.x * (Screen.height * 0.5f) / (cd * f)) * 1.15f;
                    float dx = sp.x - m.x, dy = sp.y - m.y;
                    if (dx * dx + dy * dy <= pr * pr) best = new HoverInfo { kind = "station", rock = -1, dist = Mathf.Max(0f, (origin - p).magnitude - CargoShip.HALF.x), name = "Cargo ship" };
                }
            }
        }
        return best;
    }

    public bool HoverIsLock(HoverInfo h)
    {
        return h != null && h.kind == lockKind && (lockKind != "rock" || h.rock == lockRock) && (lockKind != "raider" || h.raider == lockRaider);
    }

    /// Q: lock the hovered target, switch to a different hovered target, or release the current lock.
    public void ToggleLock()
    {
        hover = HoverPick();   // the cursor's position now, even if it moved since the last hover pass
        if (hover != null && !HoverIsLock(hover))
        {
            lockKind = hover.kind;
            _lockT = 0f;
            lockRock = hover.rock;
            lockRaider = hover.raider;
            lockDist = hover.dist;
            game.Toast("Locked on " + hover.name, false);
        }
        else if (lockKind != "")
        {
            ReleaseLock();
            game.Toast("Lock released", false);
        }
        else game.Toast(InCombat ? "Under attack · only raiders can be locked" : "Nothing under the mouse to lock on", true);
    }

    /// The smoke run's Q: a lock on a given rock.
    public void LockOnRock(int i)
    {
        lockKind = "rock";
        _lockT = 0f;
        lockRock = i;
        lockDist = Mathf.Max(0f, (belt.RockPos(i) - LaserOrigin()).magnitude - belt.radius[i]);
        game.Toast("Locked on " + belt.RockName(i), false);
    }

    /// The smoke run's Q on a raider.
    public void LockOnRaider(Raiders.Raider r)
    {
        lockKind = "raider";
        _lockT = 0f;
        lockRaider = r;
        lockRock = -1;
        lockDist = Mathf.Max(0f, (r.pos - LaserOrigin()).magnitude - Raiders.RADIUS);
        game.Toast("Locked on Raider", false);
    }

    /// Under attack: raiders are attacking right now. Only they can be locked; a rock or cargo ship lock is dropped.
    public bool InCombat { get { return game.raiders != null && game.raiders.threat > 0; } }

    public void ReleaseLock()
    {
        lockKind = "";
        lockRock = -1;
        lockRaider = null;
        lockDist = 0f;
    }

    public Vector3 LockPos()
    {
        if (lockKind == "raider" && lockRaider != null) return lockRaider.pos;
        return lockKind == "rock" ? belt.RockPos(lockRock) : carrier.truePos;
    }

    public string LockName()
    {
        return lockKind == "rock" ? belt.RockName(lockRock) : (lockKind == "raider" ? "Raider" : "Cargo ship");
    }

    /// The lock lapses when its rock breaks up or it falls far out of range (the cargo ship never goes away).
    void TickLock()
    {
        if (lockKind == "") return;
        if (lockKind != "raider" && InCombat) { ReleaseLock(); game.Toast("Under attack · lock dropped · only raiders can be locked", true); return; }
        bool gone = (lockKind == "rock" && (lockRock >= belt.count || !belt.alive[lockRock])) || (lockKind == "raider" && (lockRaider == null || lockRaider.dead));
        float r = lockKind == "rock" && !gone ? belt.radius[lockRock] : (lockKind == "raider" ? Raiders.RADIUS : CargoShip.HALF.x);
        lockDist = gone ? 0f : Mathf.Max(0f, (LockPos() - LaserOrigin()).magnitude - r);
        if (gone || lockDist > LOCK_RANGE)
        {
            game.Toast(gone ? (lockKind == "raider" ? "Lock lost · raider destroyed" : "Lock lost · rock broke up") : "Lock lost · out of range", true);
            ReleaseLock();
        }
    }

    // ---- recovery
    /// A breach: plating gone, the ship is disabled and recovery is automatic. Under a quarter, one warning.
    void CheckBreach()
    {
        float hp = State.Stat("hull").hp;
        if (State.hull <= 0f && recovery == null) { if (game.battle != null) game.battle.OnPlayerDown(); StartRecovery("breach"); }   // on the field your loss costs the meter (2026-09-23)
        else if (State.hull > 0f && State.hull < hp * 0.25f && !_lowHullWarned)
        {
            _lowHullWarned = true;
            Audio.Play("alarm");
            game.Toast("Hull under 25% · the pad mends it, one repair part per point", true);
        }
    }

    /// T: a dry tank calls for recovery.
    public void CallRecovery()
    {
        if (docked || recovery != null) return;
        if (State.fuel > 0.5f)
        {
            game.Toast("Fuel in the tank · recovery only comes for a dry ship", true);
            return;
        }
        StartRecovery("fuel");
    }

    public void StartRecovery(string reason)
    {
        if (recovery != null || docked) return;
        recovery = new Recovery { reason = reason };
        ReleaseLock();
        throttle = 0f;
        laserOn = false;
        firing = false;
        if (_laser != null) _laser.enabled = false;
        if (reason == "breach")
        {
            disabled = true;
            game.hud.WreckFlash();
            Audio.Play("alarm");
            StartDeath(recovery);
            game.Toast("Hull breach · systems down · recovery beacon sent", true);
            // raiders that were on you strip the hold and leave
            if (game.raiders != null && game.raiders.AnyAttacking)
            {
                float lost = 0f;
                foreach (var k in Data.ORE_KEYS) { float l = State.cargo[k] * 0.35f; State.cargo[k] -= l; lost += l; }
                game.raiders.StandDown();
                if (lost > 0.5f) game.Toast("Raiders stripped " + Mathf.FloorToInt(lost) + " of cargo from the hold", true);
            }
        }
        else game.Toast("Recovery requested · returning to the cargo ship", false);
    }

    /// The death: the same six ends a raider gets. The blast goes off at once and the model vanishes into it; the
    /// other kinds tumble on for a few seconds, out of control, before the fade. The fade's timing follows the kind.
    void StartDeath(Recovery R)
    {
        float roll = Random.value;
        R.kind = roll < 0.3f ? "blast" : roll < 0.5f ? "burn" : roll < 0.65f ? "chain" : roll < 0.78f ? "runaway" : roll < 0.9f ? "vent" : "dead";
        R.axis = Random.onUnitSphere;
        R.spin = Random.Range(15f, 40f);
        float show = R.kind == "blast" ? 2.4f : R.kind == "chain" ? 2.6f : R.kind == "runaway" ? 3f : 4.5f;   // seconds before the fade starts
        R.at = show + 1.6f;
        R.dur = R.at + 1.6f;
        var p = TruePos;
        switch (R.kind)
        {
            case "blast":
                Audio.Play("boom_big");
                if (game.explosions != null) game.explosions.Raider(p, vel);
                if (model != null) model.gameObject.SetActive(false);
                shake = 1f;
                break;
            case "runaway":
                Audio.Play("hit");
                R.spin = Random.Range(30f, 70f);
                R.axis = (Forward * 0.6f + Random.insideUnitSphere).normalized;
                break;
            case "dead":
                Audio.Play("hit");
                R.spin = Random.Range(50f, 90f);
                break;
            default:
                Audio.Play("hit");
                break;
        }
        if (game.sparks != null) game.sparks.Burst(p, 80, 220f, Data.Hex("#ffb060"), 1.4f, vel);
    }

    /// The wreck's tumble and its fire, frame by frame, until the fade takes it.
    void DeathUpdate(Recovery R, float dt)
    {
        if (R.kind == "" || R.kind == "blast" || R.done) return;
        var p = TruePos;
        switch (R.kind)
        {
            case "burn":
                R.spin = Mathf.Min(220f, R.spin + 45f * dt);
                R.axis = (R.axis + Random.insideUnitSphere * 0.4f * dt).normalized;
                break;
            case "chain": R.spin = Mathf.Min(60f, R.spin + 20f * dt); break;
            case "runaway": vel += Forward * 420f * dt; R.spin = Mathf.Min(140f, R.spin + 30f * dt); break;
            case "vent": break;
            case "dead": break;
        }
        transform.Rotate(R.axis, R.spin * dt, Space.World);
        if (game.explosions == null) return;
        var ex = game.explosions;
        switch (R.kind)
        {
            case "burn":
                R.flameT -= dt; while (R.flameT <= 0f) { R.flameT += 0.045f; ex.Flame(p + Random.insideUnitSphere * 10f, vel + Random.insideUnitSphere * 12f); }
                R.smokeT -= dt; while (R.smokeT <= 0f) { R.smokeT += 0.11f; ex.Smoke(p + Random.insideUnitSphere * 8f, vel + Random.insideUnitSphere * 8f); }
                R.sparkT -= dt; if (R.sparkT <= 0f && game.sparks != null) { R.sparkT = Random.Range(0.08f, 0.3f); game.sparks.Burst(p + Random.insideUnitSphere * 8f, Random.Range(3, 9), 120f, Data.Hex("#ffc070"), 1.2f, vel); }
                break;
            case "chain":
                R.popT -= dt;
                if (R.popT <= 0f)
                {
                    R.popT = Random.Range(0.1f, 0.2f);
                    var at = p + transform.right * Random.Range(-14f, 14f) + Forward * Random.Range(-10f, 8f);
                    ex.Pop(at, vel); ex.Smoke(at, vel + Random.insideUnitSphere * 10f);
                    if (game.sparks != null) game.sparks.Burst(at, 12, 160f, Data.Hex("#ffb060"), 1.3f, vel);
                    Audio.Play("hit", -4f);
                    shake = Mathf.Max(shake, 0.4f);
                }
                break;
            case "runaway":
                R.flameT -= dt; while (R.flameT <= 0f) { R.flameT += 0.03f; ex.Flame(p - Forward * Random.Range(10f, 22f) + Random.insideUnitSphere * 4f, vel - Forward * 60f); }
                R.smokeT -= dt; while (R.smokeT <= 0f) { R.smokeT += 0.07f; ex.Smoke(p - Forward * 18f + Random.insideUnitSphere * 5f, vel - Forward * 40f); }
                break;
            case "vent":
                R.ventT -= dt;
                if (R.ventT <= 0f)
                {
                    R.ventT = Random.Range(0.35f, 0.9f);
                    var at = p + transform.right * Random.Range(-14f, 14f) + Forward * Random.Range(-8f, 8f);
                    var dirOut = (at - p).sqrMagnitude > 1f ? (at - p).normalized : Random.onUnitSphere;
                    for (int k = 0; k < 6; k++) ex.Jet(at + dirOut * k * 4f, vel + dirOut * Random.Range(60f, 140f) + Random.insideUnitSphere * 15f);
                    ex.Smoke(at, vel + dirOut * 40f);
                    if (game.sparks != null) game.sparks.Burst(at, 14, 160f, Data.Hex("#ffd090"), 1.2f, vel + dirOut * 60f);
                    vel -= dirOut * Random.Range(6f, 14f);
                    R.spin = Mathf.Min(160f, R.spin + Random.Range(10f, 30f));
                    R.axis = (R.axis + Random.insideUnitSphere * 0.5f).normalized;
                    Audio.Play("laser_off", -4f);
                }
                R.smokeT -= dt; while (R.smokeT <= 0f) { R.smokeT += 0.2f; ex.Smoke(p + Random.insideUnitSphere * 6f, vel + Random.insideUnitSphere * 6f); }
                break;
            case "dead":
                R.arcT -= dt;
                if (R.arcT <= 0f)
                {
                    R.arcT = Random.Range(0.3f, 1.2f);
                    var at = p + Random.insideUnitSphere * 14f;
                    ex.Arc(at, vel);
                    if (game.sparks != null) game.sparks.Burst(at, Random.Range(6, 16), 90f, Data.Hex("#bfe8ff"), 1.1f, vel);
                    Audio.Play("zap", -6f);
                }
                break;
        }
    }

    /// Vega calls the fuel at 50%, 25% and 10% of the tank, once each on the way down; a refill above a mark re-arms it.
    void TickFuelWarnings()
    {
        float tank = State.Stat("tank").cap;
        if (tank <= 0f) return;
        float f = State.fuel / tank;
        if (f > 0.5f) _fuelStage = 0; else if (f > 0.25f && _fuelStage > 1) _fuelStage = 1; else if (f > 0.1f && _fuelStage > 2) _fuelStage = 2;
        if (docked || !game.started || recovery != null) return;
        if (f <= 0.1f && _fuelStage < 3) { _fuelStage = 3; Audio.Say("vega_fuel10"); game.Toast("Vega · fuel critical, 10%", true); }
        else if (f <= 0.25f && _fuelStage < 2) { _fuelStage = 2; Audio.Say("vega_fuel25"); game.Toast("Vega · fuel low, 25%", true); }
        else if (f <= 0.5f && _fuelStage < 1) { _fuelStage = 1; Audio.Say("vega_fuel50"); game.Toast("Vega · fuel, 50%", false); }
    }

    public string RecoveryStatus()
    {
        if (recovery != null) return recovery.done ? "Recovered · on the pad" : "Recovery · returning to the cargo ship";
        if (disabled) return "Hull breach · drifting";
        return "";
    }

    /// The drift dies away behind the fade; at the midpoint the ship is set down on the nearer dock's pad, the fee is
    /// charged, a breached hull patched and an empty tank topped up, and the bay takes it from there.
    void RecoveryUpdate(float dt)
    {
        var R = recovery;
        R.t += dt;
        DeathUpdate(R, dt);
        if (!docked && R.kind != "runaway") vel *= Mathf.Exp(-(R.kind == "" ? 1.5f : 0.3f) * dt);   // a wreck keeps most of its way
        if (!R.done && R.t >= R.at)
        {
            R.done = true;
            if (model != null && !model.gameObject.activeSelf) model.gameObject.SetActive(true);   // back from the blast
            int side = carrier.NearestSide(TruePos);
            transform.position = carrier.ToTrue(RestLocal(side)) - game.worldOffset;
            transform.rotation = LevelHeading(carrier.Dir(CargoShip.FaceLocal(side)));
            vel = carrier.vel;
            float fee = Mathf.Floor(State.credits * 0.15f);
            State.credits -= fee;
            bool breach = R.reason == "breach";
            if (breach) State.hull = Mathf.Max(State.hull, Mathf.Round(State.Stat("hull").hp * 0.35f));
            float tank = State.Stat("tank").cap;
            if (State.fuel < tank * 0.3f) State.fuel = tank * 0.3f;
            disabled = false;
            _lowHullWarned = false;
            EnterHangar(side);
            UpdateCamera(1f);
            game.Toast("Recovered to " + CargoShip.BayName(side) + " · " + Data.Fmt(fee) + " cr fee" + (breach ? " · emergency hull patch applied" : ""), false);
        }
        if (R.t >= R.dur) recovery = null;
    }

    void Fly(float dt)
    {
        var eng = State.Stat("engine");
        // steering: the cursor's offset from screen centre yaws and pitches; A/D roll; arrow keys pitch
        float yaw = 0f, pitchUp = 0f, roll = 0f;
        bool flying = CanFly;   // nothing answers while disabled or being recovered: the ship drifts
        var mp = Input.mousePosition;
        float msx = Mathf.Clamp((mp.x - Screen.width * 0.5f) / (Screen.height * STEER_R), -1f, 1f);   // full deflection STEER_R of the screen height from the centre (the half width until 2026-09-22)
        float msy = Mathf.Clamp((mp.y - Screen.height * 0.5f) / (Screen.height * STEER_R), -1f, 1f);
        rdown = mouseSteer && (Input.GetMouseButton(1) || Input.GetKey(KeyCode.C)) && game.hud != null && !game.hud.InvOpen && !game.hud.MapOpen && !game.hud.MenuVisible;   // free look: hold C (or the right button)
        if (rdown)
        {
            // free look: the mouse swings the camera instead of the ship (the ship holds its heading)
            lookYaw += Shape(msx) * 2.2f * dt;
            lookPitch = Mathf.Clamp(lookPitch - Shape(msy) * 1.8f * dt, -1.35f, 1.35f);
        }
        else
        {
            // ease the free-look camera back to straight ahead once the button is released
            lookYaw *= Mathf.Exp(-4f * dt);
            lookPitch *= Mathf.Exp(-4f * dt);
        }
        // a rock lock only brackets the rock and reads its range (2026-09-19, the user's: the laser is aimed, not locked on);
        // the cargo ship and a raider still steer the nose
        _autoSteer = flying && lockKind != "" && lockKind != "rock";
        if (_autoSteer)
        {
            // Q lock: the ship turns itself to put the locked object on the nose ray (the cargo ship or a raider,
            // which the ship follows round while the mouse works the gun) (the laser's line, not the camera's);
            // the mouse is ignored until the lock is released (roll is still yours). Proportional: full rate beyond about
            // eleven degrees off, easing in as the nose comes on, and the authority itself eases in over the first 0.4 s
            // of a lock so the turn starts gently rather than snapping to full rate
            _lockT += dt;
            float auth = Mathf.Clamp01(_lockT / 0.4f);
            auth = auth * auth * (3f - 2f * auth);
            // a locked raider is steered onto by its LEAD point, so the nose sits where a bolt fired now would meet it
            var steerAt = lockKind == "raider" && lockRaider != null && !lockRaider.dead ? LeadPoint(lockRaider) : LockPos();
            var L = transform.InverseTransformPoint(steerAt - game.worldOffset) - new Vector3(0f, 0f, 20f);
            float ey = Mathf.Atan2(L.x, L.z);
            float ep = Mathf.Atan2(L.y, Mathf.Sqrt(L.x * L.x + L.z * L.z));
            yaw = Mathf.Clamp(ey * 8f, -1f, 1f) * auth;      // a firmer gain than before (5), so the nose keeps up with a crossing raider
            pitchUp = Mathf.Clamp(ep * 8f, -1f, 1f) * auth;
        }
        else if (flying && mouseSteer && !rdown)
        {
            yaw = Shape(msx);
            pitchUp = Shape(msy);
        }
        if (flying)
        {
            // the user's flight scheme (2026-09-15): A and D roll, S pulls up and W pushes down, Q and E yaw, on top of the mouse aim
            if (Input.GetKey(KeyCode.A)) roll += 1f;
            if (Input.GetKey(KeyCode.D)) roll -= 1f;
            if (Input.GetKey(KeyCode.UpArrow)) pitchUp += 1f;     // the arrows pitch; W and S went back to the throttle (2026-09-22, the user's)
            if (Input.GetKey(KeyCode.DownArrow)) pitchUp -= 1f;
            if (Input.GetKey(KeyCode.Q)) yaw -= 1f;
            if (Input.GetKey(KeyCode.E)) yaw += 1f;
        }
        yaw = Mathf.Clamp(yaw, -1f, 1f);
        pitchUp = Mathf.Clamp(pitchUp, -1f, 1f);
        // the stick eased (2026-09-22, the user's: "the aiming movement needs to be smoothed out, it is too jerky"): the turn
        // rate follows the mouse through STEER_EASE rather than stepping to it each frame; the keys and the lock go through the same ease
        float ke = 1f - Mathf.Exp(-dt / STEER_EASE);
        _yawS = Mathf.Lerp(_yawS, yaw, ke);
        _pitchS = Mathf.Lerp(_pitchS, pitchUp, ke);
        _rollS = Mathf.Lerp(_rollS, Mathf.Clamp(roll, -1f, 1f), ke);
        yaw = _yawS; pitchUp = _pitchS; roll = _rollS;
        drifting = flying && Input.GetKey(KeyCode.Space);
        float turn = TURN * (drifting ? DRIFT_TURN : 1f);   // the drift: the nose swings much faster
        transform.Rotate(Vector3.up, yaw * turn * dt * Mathf.Rad2Deg, Space.Self);
        transform.Rotate(Vector3.right, -pitchUp * turn * dt * Mathf.Rad2Deg, Space.Self);
        transform.Rotate(Vector3.forward, roll * 1.2f * dt * Mathf.Rad2Deg, Space.Self);   // 1.2 rad/s: twice the 0.6 it had (2026-09-15)
        // the camera swing follows the stick, not the lock: an automatic turn that fed it in full swung the view past the
        // target and back as the nose arrived and the deflection dropped away
        _ctlYaw = _autoSteer ? yaw * 0.25f : yaw; _ctlPitch = _autoSteer ? pitchUp * 0.25f : pitchUp; _ctlRoll = Mathf.Clamp(roll, -1f, 1f);

        // throttle: Shift raises, Ctrl lowers (the wheel too, a tenth a notch), X cuts; holding Ctrl at zero fires the retros
        if (flying)
        {
            if (Input.GetKey(KeyCode.W)) throttle = Mathf.Min(1f, throttle + 0.7f * dt);   // W (2026-09-22, the user's: "put thrust up and down back on w and s"); Shift is the afterburner again
            if (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) throttle = Mathf.Max(0f, throttle - 0.9f * dt);   // S, Ctrl still
            if (Input.GetKey(KeyCode.X)) throttle = 0f;
            float wheel = Input.mouseScrollDelta.y;
            if (wheel != 0f && game.hud != null && !game.hud.InvOpen && !game.hud.MapOpen && !game.hud.MenuVisible) throttle = Mathf.Clamp01(throttle + Mathf.Sign(wheel) * 0.1f);
        }
        // the drift: hold Space and the engine cuts (the throttle setting is kept for the release) and the ship coasts on
        // along its momentum while the nose swings at 50° a second, against the usual 30; it is for turning round, not for stopping
        drifting = flying && Input.GetKey(KeyCode.Space);
        float abMult = State.Stat("thrusters").mult;
        afterburning = flying && throttle > 0f && !drifting && (autoBurn || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) && abMult > 1f && State.fuel > 0f;   // Shift (2026-09-22, the user's: "change afterburner to shift"); Alt from 2026-09-15, when Shift was the throttle
        float mult = afterburning ? abMult : 1f;
        thrusting = false;
        braking = false;
        var fwd = Forward;
        float spBefore = vel.magnitude;
        if (State.fuel > 0f)
        {
            if (throttle > 0f && !drifting)
            {
                vel += fwd * eng.thrust * throttle * mult * dt;
                State.fuel = Mathf.Max(0f, State.fuel - Data.FUEL_BURN * throttle * Data.BurnMult(mult) * dt);
                thrusting = true;
            }
            else if (flying && (Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && !drifting)   // S at zero fires the retros too (2026-09-22)
            {
                float sp = vel.magnitude;
                if (sp > 1f)
                {
                    float f = Mathf.Min(sp, eng.thrust * 0.4f * dt);
                    vel -= vel / sp * f;
                    State.fuel = Mathf.Max(0f, State.fuel - Data.FUEL_BURN * 0.35f * dt);
                    braking = true;
                }
            }
        }
        // the planet's pull: inverse-square from the surface value, always toward the origin (true coordinates)
        var tp = TruePos;
        float d = tp.magnitude;
        if (d > 1f && belt.planetR > 0f)
        {
            float g = Data.GRAVITY_SURFACE * Mathf.Min(1f, (belt.planetR / d) * (belt.planetR / d));
            vel -= tp / d * g * dt;
        }
        // drag, then the speed cap (thrust never pushes past it; anything above only falls away on drag)
        float dragK = throttle > 0f ? 0.32f : drifting ? 0.128f : 3f;   // no coasting at zero throttle (2026-09-23, the user asked): the ship brakes to a stop in a second or two; the drift (Space) alone coasts, at the 0.128 of an hour before (half the 0.064 it had; 0.064, twenty times below the browser's 1.28: near-Newtonian; the S retros are the stopping)
        vel *= Mathf.Exp(-dragK * dt);
        float sp2 = vel.magnitude;
        // the throttle sets the speed: the cap is the engine's top speed times the throttle (the burner multiplies it), so half
        // throttle holds half speed; anything above the cap only falls away on drag
        float lim = Mathf.Max(eng.max * mult * throttle, spBefore * Mathf.Exp(-dragK * dt));
        if (sp2 > lim) vel *= lim / sp2;
        transform.position += vel * dt;
        // the zone edge bounces you back; the planet stops you
        tp = TruePos;
        d = tp.magnitude;
        if (d > belt.worldR)
        {
            vel = Vector3.Reflect(vel, tp / d);
            transform.position -= tp / d * (d - belt.worldR);
        }
        else if (belt.planetR > 0f && d < belt.planetR + Data.SHIP_R)
        {
            vel = Vector3.zero;
            transform.position += tp / d * (belt.planetR + Data.SHIP_R - d);
        }
    }

    /// Rocks: swept along this frame's path in short steps, then resolved against a slightly generous sphere. A hard
    /// hit costs hull and shoves the rock off its rail.
    void RockContact()
    {
        var off = game.worldOffset;
        var tp = TruePos;
        var prev = _prevPos + off;
        float stepLen = (tp - prev).magnitude;
        int kSteps = Mathf.Clamp(Mathf.CeilToInt(stepLen / 24f), 1, 64);
        float reach = 60f + stepLen;
        foreach (var i in nearRocks)
        {
            if (i >= belt.count || !belt.alive[i]) continue;
            var rp = belt.RockPos(i);
            float r = belt.radius[i] * 0.92f;
            if (Mathf.Abs(rp.x - tp.x) > r * 1.5f + reach || Mathf.Abs(rp.y - tp.y) > r * 1.5f + reach || Mathf.Abs(rp.z - tp.z) > r * 1.5f + reach) continue;
            float minD = r + Data.SHIP_R;
            for (int k = 1; k <= kSteps; k++)
            {
                var wp = Vector3.Lerp(prev, tp, (float)k / kSteps);
                var to = wp - rp;
                float d = to.magnitude;
                if (d < minD && d > 0f)
                {
                    var n = to / d;
                    tp = rp + n * minD;
                    transform.position = tp - off;
                    float vn = Vector3.Dot(vel - belt.RockVel(i), n);
                    if (vn < 0f)
                    {
                        Impact(-vn, tp - n * Data.SHIP_R);
                        vel -= n * vn * 1.4f;
                        belt.Bump(i, -n, -vn);
                    }
                    break;
                }
            }
        }
        // scrap: light chunks that the ship shoves aside (and that knock the hull at speed)
        for (int s = 0; s < belt.ScrapCount; s++)
        {
            var sp = belt.ScrapPos(s);
            float sr = belt.ScrapR(s) * 0.9f;
            if (Mathf.Abs(sp.x - tp.x) > sr + reach || Mathf.Abs(sp.y - tp.y) > sr + reach || Mathf.Abs(sp.z - tp.z) > sr + reach) continue;
            var to = tp - sp;
            float d = to.magnitude;
            float minD = sr + Data.SHIP_R;
            if (d < minD && d > 0f)
            {
                var n = to / d;
                tp = sp + n * minD;
                transform.position = tp - off;
                float vn = Vector3.Dot(vel, n);
                if (vn < 0f)
                {
                    Impact(-vn, tp - n * Data.SHIP_R);
                    vel -= n * vn * 1.4f;
                }
                belt.ScrapHit(s, n, vn, Vector3.Dot(belt.ScrapVel(s), n));
            }
        }
    }

    /// The raider outpost (2026-09-19): the ship is pushed out of its core (its shield bubble while that is up) and its
    /// turret heads, and a hard knock costs plating like a rock.
    void OutpostContact()
    {
        Vector3 n; float push;
        var o = game.outpost;
        if (o != null && o.built && o.Collide(TruePos, Data.SHIP_R, out n, out push)) Bounce(n, push);
        if (game.battle != null && game.battle.Collide(TruePos, Data.SHIP_R, out n, out push)) Bounce(n, push);   // the enemy battleship (2026-09-21)
    }

    void Bounce(Vector3 n, float push)
    {
        transform.position += n * push;
        float vn = Vector3.Dot(vel, n);
        if (vn < 0f)
        {
            Impact(-vn, TruePos - n * Data.SHIP_R);
            vel -= n * vn * 1.4f;
        }
    }

    /// impact: a knock above the safe speed costs plating, shakes the camera, sparks and sounds.
    /// The gun's reach at the current level, in world units.
    public float GunReach { get { var g = State.Stat("gun"); return g.reach > 0f ? g.reach : 1800f; } }

    /// Where a bolt fired now would meet the raider (true coordinates): the intercept of a bolt at PLAYER_BOLT_SPEED
    /// with the raider's straight-line motion, or a simple lead when there is no solution. The point leads a little more
    /// than the pure intercept (LEAD_EXTRA), and the raider is taken from where it will be by the time the nose has
    /// swung onto it (NOSE_LAG), since a lock steers the nose and the nose is always a beat behind (the user found the
    /// pure solution missing a lot, 2026-09-15).
    public const float LEAD_EXTRA = 1.25f, NOSE_LAG = 0.22f;
    public Vector3 LeadPoint(Raiders.Raider r)
    {
        var o = LaserOrigin();
        var v = r.vel;
        var p = r.pos + v * NOSE_LAG - o;
        float s = Raiders.PLAYER_BOLT_SPEED;
        float a = Vector3.Dot(v, v) - s * s;
        float b = 2f * Vector3.Dot(p, v);
        float c = Vector3.Dot(p, p);
        float t;
        if (Mathf.Abs(a) < 1e-3f) t = b != 0f ? -c / b : 0f;
        else
        {
            float disc = b * b - 4f * a * c;
            if (disc < 0f) t = p.magnitude / s;
            else
            {
                float q = Mathf.Sqrt(disc);
                float t1 = (-b - q) / (2f * a), t2 = (-b + q) / (2f * a);
                t = t1 > 0f ? t1 : t2;
                if (t <= 0f) t = p.magnitude / s;
            }
        }
        return r.pos + v * (NOSE_LAG + t * LEAD_EXTRA);
    }

    /// The scene point to put the crosshair on so a bolt fired now flies through `trueTarget`: the aim mapping inverted.
    /// The bolt leaves the dish for the point on the mouse ray at gun range beyond the dish, so the dish sits off the
    /// camera and a target nearer than gun range is not simply where it appears on screen (the parallax).
    public Vector3 AimPointFor(Vector3 trueTarget)
    {
        var o = LaserOrigin() - game.worldOffset;
        var dir = (trueTarget - LaserOrigin()).normalized;
        if (cam == null) return trueTarget - game.worldOffset;
        var w = o - cam.transform.position;
        float R = w.magnitude + GunReach;
        float wd = Vector3.Dot(w, dir);
        float disc = wd * wd - w.sqrMagnitude + R * R;
        return o + dir * (-wd + Mathf.Sqrt(Mathf.Max(0f, disc)));
    }

    /// Damage that is not a collision (a raider's bolt): no speed threshold; the flash, the shake, sparks and the sound.
    public void Hurt(float dmg, Vector3 atTrue, string label, Raiders.Raider by = null, Vector3 from = default(Vector3), string who = null)
    {
        if (disabled || docked || recovery != null) return;
        float hullBefore = State.hull;
        State.Damage(dmg);
        // the glass (2026-09-23): a hit that costs hull marks the pane the shot came through, by where it came from
        if (State.hull < hullBefore) glass.Hit(hullBefore - State.hull, from == default(Vector3) ? Vector3.zero : transform.InverseTransformPoint(from - game.worldOffset) / Data.SHIP_SCALE, State.hull / State.Stat("hull").hp);
        if (game.hud != null) game.hud.HitBy(by, from == default(Vector3) ? atTrue : from, who);   // the attacker's waypoint on the HUD (2026-09-23; the damage ring the day before)
        shake = Mathf.Min(1f, 0.25f + dmg / 50f);
        Audio.Play("hit", 6f);   // louder, with a thud under it (2026-09-22, the user's: "make the sound of getting hit more intense")
        Audio.Play("boom", -12f);
        if (game.sparks != null) game.sparks.Burst(atTrue, 40 + Mathf.RoundToInt(dmg) * 2, 220f, Data.Hex("#ff7a4a"), 1.2f);
        // no toast per hit any more (2026-09-22, the user's: the notifications blocked the view): the vignette, the damage ring and the kill feed carry it
        CheckBreach();
    }

    void Impact(float speed, Vector3 atTrue)
    {
        if (hitCd > 0f) return;
        hitCd = 0.5f;
        float dmg = Mathf.Max(0f, speed - 420f) * 0.03f;   // the safe speed and the rate scaled with the 500 m/s rebalance (2026-09-21): 140 and 0.09 before
        shake = Mathf.Min(1f, 0.25f + speed / 1600f);
        Audio.Play("hit");
        if (game.sparks != null) game.sparks.Burst(atTrue, 60 + Mathf.RoundToInt(dmg) * 2, 260f, Data.Hex("#ffb060"), 1.2f);
        if (dmg > 0.5f)
        {
            float hullBefore = State.hull;
            State.Damage(dmg);
            if (State.hull < hullBefore) glass.Hit(hullBefore - State.hull, transform.InverseTransformPoint(atTrue - game.worldOffset) / Data.SHIP_SCALE, State.hull / State.Stat("hull").hp);   // the glass marks the side struck (2026-09-23)
            game.Toast("Collision · -" + Mathf.RoundToInt(dmg), true);
        }
    }

    // ---- the cargo ship: its hull, its hangar mouths, and approach control
    /// Flying into a mouth slowly enough docks the ship; anything else meeting the hull is pushed off it.
    void CarrierContact()
    {
        if (carrier == null || carrier.hold) return;
        var L = carrier.ToLocalTrue(TruePos);
        var rel = vel - carrier.vel;
        if (!carrier.InCorridor(L))
        {
            exitPending = false;   // fully clear of the bay: capture is armed again
        }
        else if (!exitPending && Mathf.Abs(L.z) < CargoShip.BAY_Z_OUT - 150f && rel.magnitude < 520f)
        {
            EnterHangar(carrier.EntrySide(L, Quaternion.Inverse(carrier.basisQ) * rel));
            return;
        }
        Vector3 cpos, cn;
        if (!carrier.Collide(L, Data.SHIP_R, out cpos, out cn)) return;
        transform.position = carrier.ToTrue(cpos) - game.worldOffset;
        var n = carrier.Dir(cn);
        float vn = Vector3.Dot(rel, n);
        if (vn < 0f)
        {
            vel += n * (-vn * 1.4f);
            if (-vn > 120f)
            {
                State.Damage((-vn - 120f) * 0.08f);   // a hard knock against the hull costs plating
                shake = Mathf.Min(1f, 0.3f + -vn / 400f);
            }
        }
    }

    /// E near the carrier: the docking cutscene (2026-09-18, shorter and without its voice lines). Approach control
    /// flies the ship in by the nearest mouth, level along the deck, to a hover over the far pad facing that pad's own
    /// mouth, then lets it down in under a second; the cameras are DockingCamera's, which end on the hangar view.
    public void StartApproach()
    {
        if (docked || cut != null || carrier == null || carrier.hold) return;
        if ((TruePos - carrier.truePos).magnitude >= Data.DOCK_RANGE)
        {
            game.Toast("Too far from the cargo ship for an approach · close to " + Data.Fm(Data.DOCK_RANGE) + " m", true);
            return;
        }
        var l0 = carrier.ToLocalTrue(TruePos);
        int entry = carrier.NearestSide(TruePos);
        int far = -entry;
        var app = CargoShip.OpeningLocal(entry) + new Vector3(0f, 0f, entry * 1400f);
        var mouth = CargoShip.OpeningLocal(entry);
        var deck = new Vector3(0f, -40f, 0f);
        var hover = CargoShip.ParkLocal(far) + new Vector3(0f, 90f, 0f);
        var pts = new List<Vector3> { l0 };
        if ((l0 - app).magnitude > 900f) pts.Add(app);
        pts.Add(mouth);
        pts.Add(deck);
        pts.Add(hover);
        float len = CurveLength(pts);
        cut = new Cut { mode = "dock", side = far, entry = entry, pts = pts, t = 0f, dur = Mathf.Clamp(len / 620f, 4f, 6.5f), phase = "fly", pt = 0f, hover = hover, park = CargoShip.ParkLocal(far), passed = Mathf.Abs(l0.z) <= CargoShip.BAY_Z_OUT, qEnd = transform.rotation };
        throttle = 0f;
        laserOn = false;
        firing = false;
        _laser.enabled = false;
        game.Toast("Approach control has the ship · " + CargoShip.BayName(far) + " · Space skips", false);
    }

    /// Enter on the pad or the Depart button: the departure cutscene (2026-09-17). Approach control lifts the ship off
    /// the pad, glides it up the deck, out through its own mouth's field and away, over DEPART_DUR seconds on the same
    /// ease as before (slow off the pad, fast by the end); the cameras are DepartureCamera's four shots, the last of
    /// which swings in behind the ship onto the chase position, so the pilot gets it at the path's speed with no cut.
    public void StartDeparture()
    {
        if (!docked || cut != null) return;
        if (hold)
        {
            game.Toast("Set a course on the nav map to leave Meridian Colony", false);
            game.OpenMap();
            return;
        }
        int b = dockSide;
        LeaveHangar();
        var pts = new List<Vector3> { CargoShip.ParkLocal(b), new Vector3(0f, -62f, b * 525f), new Vector3(0f, -50f, b * 690f), new Vector3(0f, -30f, b * 950f), new Vector3(0f, 20f, b * 1500f), new Vector3(0f, 60f, b * 2200f) };   // straight up off the pad, then along the deck and out
        cut = new Cut { mode = "depart", side = b, pts = pts, t = 0f, dur = DEPART_DUR };
        cutThrottle = 0.12f;
        game.Toast("Departing · approach control has the ship · Space skips", false);
    }

    public void SkipCut()
    {
        if (cut == null) return;
        cut.t = cut.dur;
        if (cut.mode == "dock")
        {
            cut.phase = "settle";
            cut.pt = 99f;
        }
        game.Toast("Skipped", false);
    }

    void CutUpdate(float dt)
    {
        var C = cut;
        C.t += dt;
        float k = Mathf.Min(1f, C.t / C.dur);
        float u = C.mode == "depart" ? Mathf.Pow(k, 1.15f) : k * k * (3f - 2f * k);   // depart: all but linear (2026-09-18, from an ease-in that spent most of the time inside); the segments lengthen, so it still accelerates
        if (C.mode == "depart") C.u = u;
        var p = CurvePoint(C.pts, Mathf.Min(1f, u));
        var tan = CurveTangent(C.pts, Mathf.Min(u, 0.999f));
        if (C.mode == "hold")
        {
            // the carrier flies the path; the last stretch blends onto the holding heading
            var q = CargoShip.HeadingAlong(tan);
            if (k > 0.9f) q = Quaternion.Slerp(q, CargoShip.HeadingAlong(Data.HOLD_DIR), (k - 0.9f) / 0.1f);
            carrier.SetPose(p, Quaternion.Slerp(carrier.basisQ, q, 1f - Mathf.Exp(-1.8f * dt)));
            transform.position = carrier.transform.position;
            transform.rotation = LevelHeading(carrier.Nose);
            vel = Vector3.zero;
            if (k >= 1f)
            {
                cut = null;
                carrier.SetPose(Data.HOLD_PARK, CargoShip.HeadingAlong(Data.HOLD_DIR));
                transform.position = carrier.transform.position;
                EnterBerth();
            }
            return;
        }
        if (C.mode == "dock")
        {
            vel = carrier.vel;
            if (C.phase == "fly")
            {
                transform.position = carrier.ToTrue(p) - game.worldOffset;
                // the nose follows the path outside; inside it is level along the deck, on the bay's own heading
                float dz = carrier.ToLocalTrue(TruePos).z;
                float dOut = Mathf.Clamp01((Mathf.Abs(dz) - CargoShip.BAY_Z_OUT) / 400f);
                var dHead = Vector3.Lerp(CargoShip.FaceLocal(C.side), tan, dOut);
                transform.rotation = Quaternion.Slerp(transform.rotation, LevelHeading(carrier.Dir(dHead)), 1f - Mathf.Exp(-5f * dt));
                if (!C.passed && Mathf.Abs(dz) <= CargoShip.BAY_Z_OUT) { C.passed = true; carrier.FlashField(C.entry); }
                if (k >= 1f)
                {
                    C.phase = "settle";
                    C.pt = 0f;
                    C.qEnd = transform.rotation;
                }
                return;
            }
            C.pt += dt;
            float tt = Mathf.Max(0f, C.pt - 0.15f);   // the touchdown: a beat, then 0.9 s down onto the pad (it was 0.5 and 2.5)
            float s = Mathf.Min(1f, tt / 0.9f);
            float e = s * s * (3f - 2f * s);
            var bayQ = LevelHeading(carrier.Dir(CargoShip.FaceLocal(C.side)));
            transform.position = carrier.ToTrue(Vector3.Lerp(C.hover, C.park, e)) - game.worldOffset;
            transform.rotation = Quaternion.Slerp(C.qEnd, bayQ, e);
            if (s >= 1f)
            {
                cut = null;
                EnterHangar(C.side);
            }
            return;
        }
        var prev = transform.position;
        transform.position = carrier.ToTrue(p) - game.worldOffset;
        vel = carrier.vel;
        // the nose: inside the bay it holds the parked heading, level, and the ship just takes off (2026-09-18, the
        // user's); the path's climb is followed only once it is out past the field, over the next 400 u
        float lz = carrier.ToLocalTrue(TruePos).z;
        float outK = Mathf.Clamp01((Mathf.Abs(lz) - CargoShip.BAY_Z_OUT) / 400f);
        var head = Vector3.Lerp(CargoShip.FaceLocal(C.side), tan, outK);
        transform.rotation = Quaternion.Slerp(transform.rotation, LevelHeading(carrier.Dir(head)), 1f - Mathf.Exp(-5f * dt));
        // the speed the path is flying (the carrier's own motion taken out), for the engine note and the hand-over
        float inst = dt > 0f ? ((transform.position - prev) - carrier.vel * dt).magnitude / dt : 0f;
        C.speed = C.t < 0.1f ? inst : Mathf.Lerp(C.speed, inst, 1f - Mathf.Exp(-6f * dt));
        cutThrottle = Mathf.Clamp01(0.12f + 0.88f * u);
        // out through the mouth's field, which flashes as it does in flight
        if (!C.passed && Mathf.Abs(lz) >= CargoShip.BAY_Z_OUT) { C.passed = true; carrier.FlashField(lz > 0f ? 1 : -1); }
        if (k >= 1f)
        {
            cut = null;
            vel += carrier.Dir(tan) * Mathf.Clamp(C.speed, 300f, 600f);   // as fast as the path was flying, so nothing jolts at the hand-over
            throttle = 0.5f;
            _camQ = transform.rotation;
            Debug.Log("departure: handed over at " + C.speed.ToString("0") + " u/s after " + C.t.ToString("0.0") + " s");
            game.Toast("You have the ship", false);
        }
    }

    public void EnterHangar(int side)
    {
        docked = true;
        hold = false;
        dockSide = side;
        throttle = 0f;
        vel = Vector3.zero;
        target = -1;
        laserOn = false;
        firing = false;
        _laser.enabled = false;
        exitPending = false;
        hangarT = 0f;
        cut = null;
        ReleaseLock();
        hover = null;
        _lowHullWarned = false;
        lookYaw = 0f;
        lookPitch = 0f;
        Audio.Play("dock");
        game.Toast("Docked in " + CargoShip.BayName(side) + " · stow cargo in the hangar window", false);
        game.OnDocked(true);
        State.Save();
    }

    public void LeaveHangar()
    {
        if (!docked) return;
        docked = false;
        hold = false;
        exitPending = true;
        flownOut = true;
        vel = carrier.vel;
        _camQ = transform.rotation;
        game.OnDocked(false);
        State.Save();
    }

    void DockUpdate(float dt)
    {
        if (walker == null) walker = new Walker { ship = this, game = game };
        walker.Tick(dt, walkTestWish);
        if (hold && Walking) PlaceForWalk();   // on foot at the colony: the ship stands on the pad, not at the carrier's heart
        else if (hold)
        {
            // aboard the carrier at its holding point: it drifts gently on station
            float t = State.time;
            var drift = new Vector3(Mathf.Sin(t * 0.21f) * 320f, Mathf.Sin(t * 0.17f) * 240f, Mathf.Cos(t * 0.13f) * 320f);
            float k = 1f - Mathf.Exp(-0.4f * dt);
            carrier.SetPose(Vector3.Lerp(carrier.truePos, Data.HOLD_PARK + drift, k), carrier.basisQ);
            transform.position = carrier.transform.position;
            transform.rotation = LevelHeading(carrier.Nose);
            vel = Vector3.zero;
        }
        else
        {
            // settle onto the pad and stay there, nose out of the mouth, riding along with the carrier
            var park = carrier.ToTrue(RestLocal(dockSide)) - game.worldOffset;
            float k2 = 1f - Mathf.Exp(-1.4f * dt);
            transform.position = Vector3.Lerp(transform.position, park, k2);
            transform.rotation = Quaternion.Slerp(transform.rotation, LevelHeading(carrier.Dir(CargoShip.FaceLocal(dockSide))), k2);
            vel = carrier.vel;
        }
        // the tank fills from the cargo ship's supply for free; the hull mends from its repair parts, one part per point
        float tank = State.Stat("tank").cap;
        if (State.fuel < tank)
        {
            float rate = 8f + 4f * State.up["tank"];
            float u = Mathf.Min(rate * dt, Mathf.Min(tank - State.fuel, State.shipFuel));
            if (u > 0f)
            {
                State.fuel += u;
                State.shipFuel -= u;
            }
            else if (State.shipFuel < 0.5f && !_fuelDryWarned)
            {
                _fuelDryWarned = true;
                game.Toast("Cargo ship fuel supply is dry · refuel at the Hub", true);
            }
        }
        float hp = State.Stat("hull").hp;
        if (State.hull < hp)
        {
            float u2 = Mathf.Min(REPAIR_RATE * dt, Mathf.Min(hp - State.hull, State.parts));
            if (u2 > 0f)
            {
                State.hull += u2;
                State.parts -= u2;
            }
            else if (State.parts < 0.5f && !_partsWarned)
            {
                _partsWarned = true;
                game.Toast("No repair parts left · restock at the Hub", true);
            }
        }
        // Enter departs (2026-09-18, the user's; it was Shift, the throttle key, which needed a release after docking), unless
        // the tutorial is waiting on Enter for its next card; E deposits the hold into the storage and H jumps to the Hub
        // (2026-09-18, the user's: H used to deposit)
        // on foot (or climbing back in this frame) the ship's keys rest: E is the walk's own, and nothing departs without the pilot
        if (Walking || walker.Busy || walker.boardedFrame == Time.frameCount) return;
        if (Input.GetKeyDown(KeyCode.Return) && !(game.tutorial != null && game.tutorial.WantsEnter)) StartDeparture();
        if (Input.GetKeyDown(KeyCode.E)) DepositAll();
        if (Input.GetKeyDown(KeyCode.H) && !hold && !game.zone.hub) StartWarp(Data.ZONE_HUB);
        // G: out of the seat and onto the hangar deck
        if (Input.GetKeyDown(KeyCode.G) && game.hud != null && !game.hud.InvOpen && !game.hud.MapOpen && !game.hud.MenuVisible) walker.StepOut();
    }

    /// On foot: the ship on its pad, settled (at the colony too, where it otherwise rides at the carrier's heart).
    /// Where the ship rests on a pad (carrier frame): its lowest point on the pad's top, measured off the hull as fitted,
    /// so a refit that hangs lower still sits on the pad rather than in it.
    public Vector3 RestLocal(int side)
    {
        var p = CargoShip.ParkLocal(side);
        if (model == null) return p;
        if (Time.frameCount - _lowFrame > 60 || _lowFrame < 0) { _lowFrame = Time.frameCount; _hullLow = HullLow(); }
        p.y = CargoShip.PAD_TOP - _hullLow + 0.1f;
        return p;
    }
    int _lowFrame = -1;
    float _hullLow = -15.4f;

    /// How far the visible hull reaches below the ship's origin (u, negative), from its meshes' bounds in the ship's own frame.
    float HullLow()
    {
        float low = 0f;
        bool any = false;
        foreach (var mf in model.GetComponentsInChildren<MeshFilter>(false))
        {
            var mesh = mf.sharedMesh;
            if (mesh == null || mf.gameObject.layer == COCKPIT_LAYER) continue;
            var mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || !mr.enabled) continue;
            string n = mf.gameObject.name;
            if (n.StartsWith("Exhaust") || n.StartsWith("NavLight") || n.StartsWith("Glow") || n.StartsWith("Beam")) continue;
            var bc = mesh.bounds.center; var be = mesh.bounds.size * 0.5f;
            for (int i = 0; i < 8; i++)
            {
                var w = mf.transform.TransformPoint(bc + new Vector3((i & 1) != 0 ? be.x : -be.x, (i & 2) != 0 ? be.y : -be.y, (i & 4) != 0 ? be.z : -be.z));
                low = Mathf.Min(low, transform.InverseTransformPoint(w).y);
                any = true;
            }
        }
        return any ? low : -15.4f;
    }

    public void PlaceForWalk()
    {
        int side = dockSide != 0 ? dockSide : 1;
        transform.position = carrier.ToTrue(RestLocal(side)) - game.worldOffset;
        transform.rotation = LevelHeading(carrier.Dir(CargoShip.FaceLocal(side)));
        vel = carrier.vel;
    }

    /// Holding station off the colony: the carrier is parked, you are aboard, and the market and services are open.
    public void EnterBerth()
    {
        docked = true;
        hold = true;
        dockSide = 1;
        throttle = 0f;
        vel = Vector3.zero;
        target = -1;
        laserOn = false;
        firing = false;
        _laser.enabled = false;
        hangarT = 0f;
        cut = null;
        Audio.Play("dock");
        _colonyAt = Time.time + 0.9f;
        game.Toast("Holding station off Meridian Colony · the market is open", false);
        game.OnDocked(true);
        State.Save();
    }

    /// Every arrival at the Hub: the cargo ship comes in from deep space behind its holding point, sweeps wide past the
    /// outer ring and eases onto station nose toward the hub. The path is in true world coordinates; the ship rides inside.
    public void StartHoldApproach()
    {
        if (docked || cut != null) return;
        var p = Data.HOLD_PARK;
        var f = HoldFwd();
        var r = HoldSide();
        var pts = new List<Vector3> { carrier.truePos, p - f * 95000f + r * 32000f + new Vector3(0, 11000, 0), p - f * 34000f + r * 4000f + new Vector3(0, 1500, 0), p };
        if ((carrier.truePos - pts[1]).magnitude < 20000f) pts.RemoveAt(1);
        float len = CurveLength(pts);
        cut = new Cut { mode = "hold", pts = pts, t = 0f, dur = Mathf.Clamp(len / 6500f, 14f, 28f) };
        throttle = 0f;
        game.Toast("Arriving · Meridian Colony · Space skips", false);
    }

    // ---- the warp: the cargo ship makes the jump, so you have to be aboard it. A fade to black while the zone swaps
    // underneath, then the arrival (the Hub: the holding-station flight; a belt: on the pad in the dock that faces the planet).
    /// The Contracts tab's button: the cargo ship takes the docked ship to the outpost (for fuel from its supply) or back
    /// to its orbit (free).
    public void StartTransit(bool toOutpost)
    {
        if (transit != null || warp != null || cut != null) return;
        var o = game.outpost;
        if (!docked || hold || o == null || !o.built || game.zone.id != "kessler") { game.Toast("The cargo ship runs to the outpost from a hangar pad in the Kessler Belt", true); return; }
        if (toOutpost == carrier.station) return;
        float cost = toOutpost ? Outpost.TransitCost((o.StationPos() - carrier.truePos).magnitude) : 0f;
        if (State.shipFuel < cost) { game.Toast("Not enough cargo ship fuel for the run · " + Data.Fmt(cost) + " needed · refuel at the Hub", true); return; }
        State.shipFuel -= cost;
        transit = new Transit { toOutpost = toOutpost };
        game.OnDocked(false);
        Audio.Play("chime");
        game.Toast(toOutpost ? "Cargo ship under way to the raider outpost · " + Data.Fmt(cost) + " fuel from the supply" : "Cargo ship returning to its orbit", false);
    }

    void TransitUpdate(float dt)
    {
        var T = transit;
        T.t += dt;
        // the engines spool up to the move and down after it (Game feeds cutThrottle to the engine sound)
        cutThrottle = T.t < TRANSIT_MOVE_AT ? Mathf.Clamp01(T.t / 2.5f) : Mathf.Clamp01(1f - (T.t - TRANSIT_MOVE_AT - 1.5f) / 2f);
        if (!T.moved && T.t >= TRANSIT_MOVE_AT)
        {
            T.moved = true;
            var o = game.outpost;
            carrier.station = T.toOutpost;
            if (T.toOutpost) carrier.SetPose(o.StationPos(), CargoShip.HeadingAlong(o.pos - o.StationPos()));
            else carrier.Place();   // back onto its orbit, where it left it
            // the docked ship goes with it, onto its pad; the floating origin re-centres on it this frame
            transform.position = carrier.ToTrue(RestLocal(dockSide)) - game.worldOffset;
            transform.rotation = LevelHeading(carrier.Dir(CargoShip.FaceLocal(dockSide)));
            vel = carrier.vel;
            UpdateCamera(1f);
            State.raidStation = T.toOutpost;
            Audio.Play("dock");
            State.Save();
        }
        if (T.t >= TRANSIT_DUR)
        {
            transit = null;
            cutThrottle = 0f;
            game.OnDocked(true);
            var o = game.outpost;
            game.Toast(T.toOutpost ? "Cargo ship on station · the raider outpost is " + Data.Fm((o.pos - TruePos).magnitude) + " m off the bow" : "Cargo ship back on its orbit", false);
        }
    }

    public void StartWarp(Data.Zone z)
    {
        if (warp != null || transit != null) return;
        if (!docked)
        {
            game.Toast("Dock with the cargo ship before warping · it makes the jump", true);
            return;
        }
        if (z.id == game.zone.id) return;
        warp = new Warp { z = z, t = 0f, loaded = false, skip = false, fromHold = hold };
        game.OnDocked(false);
        Audio.Play("chime");
        Audio.Play("warp_charge");
        game.Toast("Jump · " + z.name + " · " + Data.ZoneLy(game.zone, z) + " ly · Space skips", false);
    }

    static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    /// 0 = clear, 1 = black: the HUD's fade for the jump.
    public float WarpFade()
    {
        if (recovery != null)
        {
            float rt = recovery.t, at = recovery.at, dur = recovery.dur;
            return rt < at ? SmoothStep(at - 1.2f, at, rt) : 1f - SmoothStep(at + 0.3f, dur, rt);
        }
        if (transit != null)
        {
            float tt = transit.t;
            return tt < TRANSIT_MOVE_AT ? SmoothStep(TRANSIT_MOVE_AT - 1.4f, TRANSIT_MOVE_AT, tt) : 1f - SmoothStep(TRANSIT_MOVE_AT + 1f, TRANSIT_MOVE_AT + 2.4f, tt);
        }
        if (warp == null) return 0f;
        float t = warp.t;
        if (warp.loaded) return warp.skip ? 0f : 1f - SmoothStep(WARP_LOAD_AT + 1.1f, WARP_LOAD_AT + 2.3f, t);
        return SmoothStep(WARP_LOAD_AT - 1.2f, WARP_LOAD_AT, t);
    }

    void WarpUpdate(float dt)
    {
        var W = warp;
        W.t += dt;
        if (!W.skip && !_warpVoiced && W.t >= 0.4f) { _warpVoiced = true; Audio.Say("warp_ready"); }
        if (!W.loaded && (W.skip || W.t >= WARP_LOAD_AT))
        {
            W.loaded = true;
            _warpVoiced = false;
            Audio.Play("warp_jump");
            docked = false;
            hold = false;
            cut = null;
            game.WarpLoad(W.z);   // swaps the zone and places the carrier and ship for the arrival
        }
        if (W.loaded && (W.skip || W.t >= WARP_DUR))
        {
            warp = null;
            game.WarpDone(W.z);
        }
    }

    // ---- the market, only while holding station at the Hub
    public void Sell(string[] keys, bool fromHold, bool fromStore)
    {
        float cr;
        var was = new float[keys.Length];
        for (int i = 0; i < keys.Length; i++) was[i] = State.Demand(keys[i]);
        float units = State.Sell(keys, fromHold, fromStore, out cr);
        if (units < 0.5f)
        {
            game.Toast("Nothing to sell", true);
            return;
        }
        Audio.Play("cash");
        // the ore this sale pushed down furthest, when it is enough to matter: the pilot hears why the price fell
        string flooded = "";
        float low = 0.8f;
        for (int i = 0; i < keys.Length; i++)
        {
            float d = State.Demand(keys[i]);
            if (d >= low || was[i] - d < 0.05f) continue;
            low = d;
            flooded = " · " + Data.ORES[Data.OreIndex(keys[i])].name + " is flooding the market, its price is down " + Mathf.RoundToInt((1f - d) * 100f) + "%";
        }
        game.Toast("Sold " + Mathf.RoundToInt(units) + " · +" + Data.Fmt(cr) + " cr" + flooded, false);
        game.OnDocked(true);
    }

    public void RefuelCargoShip()
    {
        float cost; bool partial; string msg;
        float u = State.RefuelCargoShip(out cost, out partial, out msg);
        if (u < 1f) { game.Toast(msg, true); return; }
        _fuelDryWarned = false;
        game.Toast("Refuelled " + Mathf.FloorToInt(u) + " · " + Data.Fmt(cost) + " cr" + (partial ? " · out of credits before full" : ""), false);
        game.OnDocked(true);
    }

    public void BuyParts()
    {
        float cost; bool partial; string msg;
        float n = State.BuyParts(out cost, out partial, out msg);
        if (n < 1f) { game.Toast(msg, true); return; }
        _partsWarned = false;
        game.Toast("Restocked " + Mathf.RoundToInt(n) + " repair parts · " + Data.Fmt(cost) + " cr" + (partial ? " · out of credits before full" : ""), false);
        game.OnDocked(true);
    }

    public void DepositAll()
    {
        float had = State.CargoTotal();
        float moved = State.StowAll();
        if (moved < 0.5f)
        {
            game.Toast(had > 0.5f ? "Cargo ship storage is full" : "Nothing in the hold to stow", true);
            return;
        }
        Audio.Play("stow");
        game.Toast("Stowed " + Mathf.RoundToInt(moved) + " aboard the cargo ship" + (State.CargoTotal() > 0.5f ? " · storage full, the rest stays in the hold" : ""), false);
        State.Save();
        game.OnDocked(true);   // the panel re-reads the hold
    }

    public void TakeAll()
    {
        float moved = State.TakeAll();
        if (moved < 0.5f)
        {
            game.Toast(State.StoreTotal() > 0.5f ? "No room in the hold" : "Storage is empty", true);
            return;
        }
        Audio.Play("stow");
        game.Toast("Took " + Mathf.RoundToInt(moved) + " back aboard", false);
        State.Save();
        game.OnDocked(true);
    }

    // ---- paths: a Catmull-Rom curve through the points
    public static Vector3 CurvePoint(List<Vector3> pts, float u)
    {
        int n = pts.Count - 1;
        float f = Mathf.Clamp(u, 0f, 0.9999f) * n;
        int i = Mathf.FloorToInt(f);
        float t = f - i;
        var p0 = pts[Mathf.Max(i - 1, 0)];
        var p1 = pts[i];
        var p2 = pts[Mathf.Min(i + 1, n)];
        var p3 = pts[Mathf.Min(i + 2, n)];
        return 0.5f * ((2f * p1) + (-p0 + p2) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t * t + (-p0 + 3f * p1 - 3f * p2 + p3) * t * t * t);
    }

    public static Vector3 CurveTangent(List<Vector3> pts, float u)
    {
        var a = CurvePoint(pts, Mathf.Max(0f, u - 0.004f));
        var b = CurvePoint(pts, Mathf.Min(1f, u + 0.004f));
        var d = b - a;
        return d.sqrMagnitude > 1e-9f ? d.normalized : Vector3.forward;
    }

    public static float CurveLength(List<Vector3> pts)
    {
        float len = 0f;
        var prev = CurvePoint(pts, 0f);
        for (int i = 1; i <= 64; i++)
        {
            var p = CurvePoint(pts, i / 64f);
            len += (p - prev).magnitude;
            prev = p;
        }
        return len;
    }

    // ---- the laser, radar, overcharge
    void TickLaser(float dt)
    {
        firing = autoFire || Input.GetKey(KeyCode.L) || Input.GetMouseButton(0);   // Space is the drift brake now
        float reach = State.Stat("range").reach;
        var fwd = Forward;
        var origin = TruePos + fwd * 20f;
        target = belt.RayHit(origin, fwd, reach);
        laserOn = false;
        _laser.enabled = false;
        // the weak spot: a fresh seam the first time the nose ray lands on a rock the laser can cut
        if (target >= 0 && target != wsRock && !docked && (belt.ore[target] < 0 || Data.ORES[belt.ore[target]].unlock <= State.up["laser"] + 1)) PlaceWeakSpot(target);
        // 1, 2 and 3 pick the weapon (the wheel is the throttle now)
        if (CanFly && !docked && game.hud != null && !game.hud.InvOpen && !game.hud.MapOpen && !game.hud.MenuVisible)
        {
            if (Input.GetKeyDown(KeyCode.Alpha1) && weapon != "laser") { weapon = "laser"; game.Toast("Mining laser selected", false); }
            if (Input.GetKeyDown(KeyCode.Alpha2) && weapon != "gun") { weapon = "gun"; game.Toast("Autocannon selected", false); }
            if (Input.GetKeyDown(KeyCode.Alpha3) && weapon != "rocket") { weapon = "rocket"; game.Toast("Seeker rockets selected", false); }
        }
        // the autocannon: the raider under the nose (or the locked one, across the forward half); with the cannon selected a
        // rock in the way does not stop the shot
        raiderTarget = null;
        gunFiring = false;
        _gunCd -= dt;
        _gunWarnT -= dt;
        var gun = State.Stat("gun");
        // the gun aims straight down the nose, like the laser: the mouse steers the ship and the nose is the aim
        aimDir = fwd;
        if (game.raiders != null && (target < 0 || weapon != "laser"))
        {
            float gunReach = gun.reach > 0f ? gun.reach : 1800f;
            // the locked raider first: the cannon rides the dish turret, so it tracks a lock across the forward arc
            if (lockKind == "raider" && lockRaider != null && !lockRaider.dead)
            {
                var to = lockRaider.pos - origin;
                if (to.magnitude <= gunReach && Vector3.Dot(to.normalized, fwd) > Mathf.Cos(90f * Mathf.Deg2Rad)) raiderTarget = lockRaider;   // the dish turret covers the whole forward half
            }
            if (raiderTarget == null) raiderTarget = game.raiders.NearestInCone(origin, aimDir, gunReach, Mathf.Cos(4f * Mathf.Deg2Rad));
        }
        // the heat: up while it fires, down while it does not; full is a lockout until it has cooled well down
        bool wantGun = firing && weapon == "gun";
        if (wantGun && !gunOverheated)
        {
            gunHeat = Mathf.Min(1f, gunHeat + dt / GUN_HEAT_TIME);
            if (gunHeat >= 1f) { gunOverheated = true; Audio.Play("laser_off", -2f); game.Toast("Autocannon overheated · let it cool", true); }
        }
        else
        {
            gunHeat = Mathf.Max(0f, gunHeat - dt / GUN_COOL_TIME);
            if (gunOverheated && gunHeat <= GUN_COOL_TO) { gunOverheated = false; Audio.Play("chime", -6f); }
        }
        if (wantGun && !gunOverheated)
        {
            // the cannon selected: bolts straight down the nose
            gunFiring = true;
            if (_gunCd <= 0f)
            {
                _gunCd = 1f / gun.rate;
                game.raiders.Fire(origin, aimDir, gun.mult, true);   // leading the target is the pilot's job
                Audio.Shot("blaster");   // the user's own clip, on its own source so it lands on the shot
            }
            TickSpot(dt, false, _spotPos);
            return;
        }
        if (wantGun) { TickSpot(dt, false, _spotPos); return; }   // overheated: the trigger does nothing until it cools
        // the seekers: one leaves per trigger pull once the tube has reloaded, after the locked raider, else the nearest
        // ahead, else the nearest in reach; the magazine restocks on the pad
        var rk = State.Stat("rocket");
        if (docked || State.rockets < 0) State.rockets = rk.slots;
        if (docked || State.flares < 0) State.flares = Mathf.Max(State.flares, FLARES);   // the flares restock on the pad too (a workshop pack above four is kept)
        rocketCd = Mathf.Max(0f, rocketCd - dt);
        _rocketWarnT -= dt;
        if (weapon == "rocket")
        {
            bool pull = autoFire || Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.L);
            if (pull && !docked && game.raiders != null && rocketCd <= 0f)
            {
                if (State.rockets <= 0)
                {
                    if (_rocketWarnT <= 0f) { _rocketWarnT = 3f; game.Toast("No rockets left · the pad restocks them", true); Audio.Play("laser_off", -4f); }
                }
                else
                {
                    var who = game.raiders.Acquire(origin, fwd, rk.reach, lockKind == "raider" ? lockRaider : null);
                    if (who == null) { if (_rocketWarnT <= 0f) { _rocketWarnT = 3f; game.Toast("No raider within " + Data.Fm(rk.reach) + " m for a rocket", true); } }
                    else
                    {
                        game.raiders.Launch(origin, fwd, vel, who);
                        State.rockets--;
                        rocketCd = rk.rate;
                        Audio.Play("rocket_launch", 2f);
                    }
                }
            }
            TickSpot(dt, false, _spotPos);
            return;
        }
        if (firing && weapon == "laser" && raiderTarget != null && target < 0)
        {
            // the laser selected with a raider in the sights: a reminder, and no beam
            if (_gunWarnT <= 0f) { _gunWarnT = 4f; game.Toast("Raider in the sights · the scroll wheel selects the autocannon", true); }
            TickSpot(dt, false, _spotPos);
            return;
        }
        if (!firing) { TickSpot(dt, false, _spotPos); return; }
        var end = origin + fwd * reach;
        if (target >= 0)
        {
            float oc = (overcharge && State.fuel > 0f) ? State.Stat("overcharge").mult : 1f;
            bool canCut = belt.ore[target] < 0 || Data.ORES[belt.ore[target]].unlock <= State.up["laser"] + 1;
            // the beam ends where the nose ray meets the rock (2026-09-19, the user's: it used to bend onto the rock's centre,
            // which read as a lock-on): the ray's entry into a sphere of 0.85 of the radius, since the meshes sit inside the
            // nominal sphere; a grazing hit outside that sphere lands at the ray's closest point, pulled in onto it
            var rp = belt.RockPos(target);
            float rc = belt.radius[target] * 0.85f;
            var toC = rp - origin;
            float along = Vector3.Dot(toC, fwd);
            float off2 = toC.sqrMagnitude - along * along;
            if (off2 < rc * rc) end = origin + fwd * (along - Mathf.Sqrt(rc * rc - off2));
            else end = rp + (origin + fwd * along - rp).normalized * rc;
            if (canCut)
            {
                laserOn = true;
                float rate = State.Stat("laser").rate * oc * (1f + 0.25f * State.lens);   // a Voidcrystal lens from the workshop adds a quarter each (2026-09-20)
                // the beam on the seam: the cut at WS_MULT, and the charge toward the crack
                wsHit = wsRock == target && (end - (rp + wsLocal)).sqrMagnitude < wsR * wsR;
                if (wsHit) rate *= WS_MULT;
                belt.Damage(target, rate * 5f * dt);
                if (wsHit)
                {
                    wsCharge = Mathf.Min(1f, wsCharge + dt / WS_HOLD);
                    if (wsCharge >= 1f) { CrackWeakSpot(); wsHit = true; }
                }
                if (oc > 1f)
                {
                    State.fuel = Mathf.Max(0f, State.fuel - Data.OVER_BURN * oc * dt);
                    if (State.fuel <= 0f)
                    {
                        overcharge = false;
                        game.Toast("Overcharge off · fuel tank dry", true);
                    }
                }
                if (belt.hp[target] <= 0f)
                {
                    game.BreakRock(target);
                    target = -1;
                }
            }
        }
        _laser.enabled = true;
        _laser.SetPosition(0, Cockpit ? DishFocusScene() + fwd * 90f : DishFocusScene());   // in the cockpit the beam starts out past the nose: from the eye its first metres filled the view (2026-09-21)
        _laser.SetPosition(1, end - game.worldOffset);
        TickSpot(dt, laserOn && target >= 0, end);
    }

    /// heatFx.update: the beam takes a full 30 s on a rock to reach white heat and cools off over about 10 s once it
    /// comes off; moving to a new rock leaves half the heat behind. The stone's own surface glow, the spot glow, the
    /// light and the sparks all follow the heat.
    void TickSpot(float dt, bool active, Vector3 hitTrue)
    {
        int key = active ? target : -1;
        if (key >= 0 && key != _spotKey) spotHeat *= 0.5f;
        if (key >= 0) { _spotKey = key; _spotPos = hitTrue; }
        spotHeat = Mathf.Clamp01(spotHeat + (active ? dt / 30f : -dt / 10f));
        float h = spotHeat;
        bool on = h > 0.01f;
        float r = _spotKey >= 0 && _spotKey < belt.count ? belt.radius[_spotKey] : 40f;
        belt.SetSpotHeat(0, _spotPos, on ? h : 0f, Mathf.Min(r * 0.9f, 8f + r * 0.05f + 22f * h));
        if (_spotGlow == null) BuildSpotFx();
        _spotGlow.gameObject.SetActive(on);
        _spotLight.enabled = on;
        if (!on) return;
        var cold = new Color(1f, 0.18f, 0.03f);
        var warm = new Color(1f, 0.6f, 0.23f);
        var white = new Color(1f, 0.95f, 0.82f);
        var col = h < 0.5f ? Color.Lerp(cold, warm, h * 2f) : Color.Lerp(warm, white, (h - 0.5f) * 2f);
        float flick = 0.92f + Random.value * 0.16f;
        var scenePos = _spotPos - game.worldOffset;
        _spotGlow.position = scenePos;
        _spotGlow.localScale = Vector3.one * (4f + 14f * h) * flick;
        _spotMat.SetColor("_Color", new Color(col.r, col.g, col.b, 0.2f + 0.6f * h));
        _spotLight.transform.position = scenePos;
        _spotLight.color = col;
        _spotLight.intensity = h * h * 6f * flick;
        if (active && _spotKey >= 0 && game.sparks != null)
        {
            var nrm = (_spotPos - belt.RockPos(_spotKey)).normalized;
            game.sparks.Emit(_spotPos, nrm, h, dt);   // a shower of streaks off the surface, more and hotter as the spot heats
            if (h > 0.3f)
            {
                _burnT += dt;
                if (_burnT > 0.1f)
                {
                    _burnT = 0f;
                    belt.Scorch(_spotKey, _spotPos, Mathf.Min(r * 0.5f, 6f + r * 0.04f + 10f * h));   // the burn trail, once the spot is hot
                }
            }
        }
    }

    /// The spot's glow (an additive sphere) and its light, made on first use.
    void BuildSpotFx()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = "LaserSpot";
        Destroy(go.GetComponent<Collider>());
        _spotMat = new Material(Game.Sh("BeltRunner/Spark"));
        _spotMat.SetColor("_Color", new Color(1f, 0.3f, 0.05f, 0.3f));
        var mr = go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = _spotMat;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _spotGlow = go.transform;
        var lg = new GameObject("LaserSpotLight");
        _spotLight = lg.AddComponent<Light>();
        _spotLight.type = LightType.Point;
        _spotLight.range = 220f;
        _spotLight.intensity = 0f;
        _spotLight.shadows = LightShadows.None;
    }

    public void Radar()
    {
        if (radarCd > 0f) return;
        radarCd = Data.PULSE_CD;
        radarPulsed = true;
        Audio.Play("radar_ping");
        float range = State.Stat("scanner").range;
        if (_pulseSphere != null) { _pulseT = 0f; _pulseRange = range; _pulseOrigin = TruePos; }
        scanCount = belt.Scan(TruePos, range, -1, range / Data.PULSE_TIME, out scanNearest, out scanDist);
        if (scanCount == 0) game.Toast("Radar: no ore within " + Data.Fm(range) + " m", true);
        else game.Toast("Radar: " + scanCount + " ore rocks within " + Data.Fm(range) + " m · nearest " + belt.RockName(scanNearest) + " at " + Data.Fm(scanDist) + " m", false);
    }

    /// B: a flare (2026-09-19). A burning decoy dropped just behind the ship, thrown back off its way, that the outpost's
    /// seeker rockets go for instead of the ship. Four aboard, restocked on the pad, one every FLARE_CD.
    public void Flare()
    {
        if (docked || !CanFly || cut != null || game.raiders == null || flareCd > 0f) return;
        if (State.flares <= 0)
        {
            game.Toast("No flares left · the pad restocks them", true);
            Audio.Play("laser_off", -4f);
            return;
        }
        State.flares--;
        flareCd = FLARE_CD;
        int lured = game.raiders.LaunchFlare(TruePos - Forward * 40f, vel - Forward * 150f + Random.insideUnitSphere * 40f);
        Audio.Play("retro", 3f);
        game.Toast("Flare away" + (lured > 0 ? " · " + lured + (lured == 1 ? " rocket" : " rockets") + " decoyed" : "") + " · " + State.flares + " left", lured == 0 && game.raiders.HostileRockets > 0);
    }

    void ToggleOvercharge()
    {
        float m = State.Stat("overcharge").mult;
        if (m <= 1f)
        {
            game.Toast("No laser overcharge fitted · it is an upgrade in the hangar window", true);
            return;
        }
        overcharge = !overcharge;
        Audio.Play("chime");
        game.Toast(overcharge ? "Laser overcharge armed · ×" + m + " damage · draws " + (Data.OVER_BURN * m).ToString("0.0") + " fuel/s while cutting" : "Laser overcharge off", false);
    }

    // ---- cameras
    /// The chase camera in flight and during the departure taxi; a camera by the entry mouth during the approach; on
    /// the pad a slow walk round the ship inside the bay.
    public void UpdateCamera(float dt)
    {
        float s = Data.SHIP_SCALE;
        // the cockpit view's culling: in flight, and over the last of the departure's blend into the cockpit
        SetCockpitCulling(Cockpit && ((cut == null && !docked && warp == null) || (cut != null && cut.mode == "depart" && cut.t > cut.dur - 0.08f)));   // and only the last frames of the departure's blend, once the camera is inside: for the last 0.9 s the hull vanished while the camera was still outside and the cabin stood in its place (2026-09-22, the user's)
        if (warp != null)
        {
            // the exterior shot: behind and beside the carrier as it jumps, ahead of it as it arrives
            if (warp.loaded) CarrierShot(new Vector3(12500f, 3600f, 7200f), new Vector3(600f, 0f, 0f));
            else CarrierShot(new Vector3(-12000f, 3200f, 6900f), new Vector3(2400f, 0f, 0f));
            return;
        }
        if (cut != null && cut.mode == "hold")
        {
            CarrierShot(new Vector3(-12500f, 3600f, 7200f), new Vector3(600f, 0f, 0f));
            return;
        }
        // on foot: the camera is the pilot's eye, with a near plane fit for a person (the ship's 2 u cut the deck at your feet)
        cam.nearClipPlane = docked && Walking ? 0.25f : 2f;
        if (docked && Walking)
        {
            walker.Camera(cam, dt);
            return;
        }
        if (docked && hold)
        {
            HoldingCamera(dt);
            return;
        }
        if (cut != null && cut.mode == "dock")
        {
            DockingCamera(dt);
            return;
        }
        if (cut != null && cut.mode == "depart")
        {
            DepartureCamera(dt);
            return;
        }
        if (docked)
        {
            HangarCamera(dt);
            return;
        }
        _camQ = Quaternion.Slerp(_camQ, transform.rotation, 1f - Mathf.Exp(-7f * dt));
        // the field of view: out on the afterburner (further with the bigger refits), in on the drift,
        // a touch out with speed otherwise
        var eng = State.Stat("engine");
        float spFrac = eng.max > 0f ? Mathf.Clamp01(vel.magnitude / eng.max) : 0f;
        float fov0 = Cockpit ? COCKPIT_FOV : FOV;   // the cockpit lens is wider
        float fovWant = fov0 + 4f * spFrac;
        // the burner's intensity, and a kick in the field of view the instant it lights
        bool wasBurning = burnK > 0.5f;
        burnK = Mathf.Lerp(burnK, afterburning ? 1f : 0f, 1f - Mathf.Exp(-(afterburning ? 3f : 2f) * dt));
        if (afterburning && !wasBurning && burnK > 0.5f) _burnKick = 1f;
        _burnKick *= Mathf.Exp(-5f * dt);
        // the burner leaves the lens alone (2026-09-22, the user asked for no zoom on the burner; a 5-degree widening came and went on 2026-09-23)
        if (drifting) fovWant = fov0 - 9f;
        _fov = Mathf.Lerp(_fov, fovWant, 1f - Mathf.Exp(-(fovWant > _fov ? 3f : 4f) * dt));
        cam.fieldOfView = _fov;
        glass.Tick(State.hull, State.Stat("hull").hp);   // the marks' flashes settle; the hull whole again wipes the glass
        if (Cockpit) TickCockpit();   // the dash screens and the button lights
        // the turn: the chase camera hangs back on the outside of the turn, the look point leads into it, and the frame
        // banks a little with the yaw (roll input tips it too); everything eased so it settles rather than snaps
        float k = 1f - Mathf.Exp(-5f * dt);
        camYaw = Mathf.Lerp(camYaw, CanFly ? _ctlYaw : 0f, k);
        camPitch = Mathf.Lerp(camPitch, CanFly ? _ctlPitch : 0f, k);
        camRoll = Mathf.Lerp(camRoll, CanFly ? _ctlRoll : 0f, k);
        // free look turns the camera relative to the hull; the chase offset stays rigid on the ship's position
        Vector3 camPos, look, u;
        ChasePose(out camPos, out look, out u);
        float jitter = Cockpit ? COCKPIT_RUMBLE : 1f;   // the same jitter in the cockpit threw the walls about (2026-09-21)
        if (shake > 0f)
        {
            shake = Mathf.Max(0f, shake - dt * 1.8f);
            float sh = shake * shake * 6f * (Cockpit ? COCKPIT_HIT : 1f);
            camPos += new Vector3(Random.Range(-sh, sh), Random.Range(-sh, sh), Random.Range(-sh, sh));
        }
        // the burner's rumble: a low jitter, harder with the bigger refits
        if (burnK > 0.02f)
        {
            float rb = burnK * (0.35f + 0.12f * State.Stat("thrusters").mult) * s * jitter;
            camPos += new Vector3(Random.Range(-rb, rb), Random.Range(-rb, rb), Random.Range(-rb, rb));
        }
        cam.transform.position = camPos;
        cam.transform.rotation = Quaternion.LookRotation(look - camPos, u);
    }

    /// Hangar view: a camera on a slow elliptical walk round the pad, kept inside the bay walls, looking at the ship.
    void HangarCamera(float dt)
    {
        hangarT += dt;
        float a = hangarT * 0.16f;
        int side = dockSide != 0 ? dockSide : (cut != null ? cut.side : 1);
        var park = CargoShip.ParkLocal(side);
        var camL = new Vector3(190f * Mathf.Cos(a), park.y + 56f + 28f * Mathf.Sin(a * 0.7f), park.z + 250f * Mathf.Sin(a));
        var cp = carrier.ToTrue(camL) - game.worldOffset;
        cam.transform.position = cp;
        cam.transform.rotation = Quaternion.LookRotation(transform.position + carrier.Dir(new Vector3(0f, 6f, 0f)) - cp, carrier.Dir(Vector3.up));
        _camQ = transform.rotation;
    }

    // ---- the cockpit view
    /// P: cockpit or chase. The hull's parts go on HULL_LAYER as the view is entered (and again now and then, since the
    /// fitting variants arrive later), so the camera inside the hull sees out.
    public void ToggleCockpit()
    {
        State.cockpitView = !State.cockpitView;
        if (State.cockpitView) ApplyLayers();
        Audio.Play("ui_tab");
        game.Toast(State.cockpitView ? "Cockpit view · P for the chase camera" : "Chase camera · P for the cockpit", false);
        State.Save();
    }

    // ---- the cockpit interior (2026-09-21): Astra's model (cockpit_interior.glb in StreamingAssets, the v1 handoff),
    // loaded at the ship's origin beside the model and scaled by the ship scale, so its `eye` empty lands on COCKPIT and
    // the offset is never applied twice. Its three screens are world-space UGUI canvases on the canvas_l/c/r mounts
    // (the placeholder quads switched off), its four buttons carry labels on their mounts and light their indicator
    // meshes with the weapon, the lock and the radar. Until the model lands the primitive frame stands in.
    public string cockpitState = "pending";
    public readonly Glass glass = new Glass();   // the cockpit glass and its damage (2026-09-23, Astra's cockpit_glass v1)
    Transform _eye;
    Transform _cockpitFallback;
    Text _dashHull, _dashShield, _dashFuel, _dashCargo, _dashSpeed, _dashThrottle, _dashAssist;
    Ui.SegBar _barHull, _barShield, _barFuel, _barCargo, _barThrottle;
    Text _tgtKind, _tgtName, _tgtRows, _tgtTool;
    Ui.SegBar _tgtHp, _tgtWs;
    Text _tgtHpLbl, _tgtWsLbl;
    RectTransform _radarPane;
    readonly Image[] _radarDots = new Image[18];
    readonly Material[] _btnMat = new Material[4];
    readonly Text[] _btnText = new Text[4];
    int _dashFrame;
    static readonly Color DASH_BG = new Color(0.016f, 0.028f, 0.055f, 1f);
    static readonly Color BTN_OFF = new Color(0.04f, 0.08f, 0.11f);
    static readonly Color BTN_AMBER = new Color(1f, 0.62f, 0.2f) * 2.2f;
    static readonly Color BTN_CYAN = new Color(0.35f, 0.85f, 1f) * 2.2f;
    static readonly Color BTN_CYAN_DIM = new Color(0.12f, 0.3f, 0.38f);

    void BuildCockpit()
    {
        var root = new GameObject("Cockpit");
        root.transform.SetParent(transform, false);   // the ship's origin: the model's own transforms do the rest
        _cockpitFrame = root.transform;
        BuildCockpitFallback(root.transform);
        root.SetActive(false);
        LoadCockpit();
        LoadGlass();
    }

    /// Astra's glass add-on (2026-09-23): the three panes in v2's apertures, loaded beside the interior at the same
    /// origin and scale, on the cockpit layer, then bound to `glass`, which gives them the game's material and lays the marks.
    async void LoadGlass()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.streamingAssetsPath, "cockpit_glass.glb");
            if (!System.IO.File.Exists(path)) { glass.state = "no glb"; return; }
            var bytes = System.IO.File.ReadAllBytes(path);
            var gltf = new GLTFast.GltfImport();
            bool ok = await gltf.Load(bytes);
            if (!ok || this == null || _cockpitFrame == null) { glass.state = "load failed"; return; }
            var holder = new GameObject("Glass");
            holder.transform.SetParent(_cockpitFrame, false);
            holder.transform.localScale = Vector3.one * Data.SHIP_SCALE;   // as the interior: the root's ×3, no flip, no turn
            ok = await gltf.InstantiateSceneAsync(holder.transform, 0);
            if (!ok || this == null || _cockpitFrame == null) { glass.state = "scene failed"; return; }
            foreach (var t in holder.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = COCKPIT_LAYER;
            glass.Bind(holder.transform);
        }
        catch (System.Exception e)
        {
            glass.state = "error " + e.Message;
        }
    }

    async void LoadCockpit()
    {
        try
        {
            string path = System.IO.Path.Combine(Application.streamingAssetsPath, "cockpit_interior.glb");
            if (!System.IO.File.Exists(path)) { cockpitState = "no glb"; return; }
            var bytes = System.IO.File.ReadAllBytes(path);
            var gltf = new GLTFast.GltfImport();
            bool ok = await gltf.Load(bytes);
            if (!ok || this == null || _cockpitFrame == null) { cockpitState = "load failed"; return; }
            var holder = new GameObject("Interior");
            holder.transform.SetParent(_cockpitFrame, false);
            holder.transform.localScale = Vector3.one * Data.SHIP_SCALE;   // the root's ×3, as the handoff asks; no flip, no turn
            ok = await gltf.InstantiateSceneAsync(holder.transform, 0);
            if (!ok || this == null || _cockpitFrame == null) { cockpitState = "scene failed"; return; }
            var h = holder.transform;
            _eye = FindDeep(h, "eye");
            // the screens: the placeholder glass off, a canvas on each mount
            foreach (var mr in h.GetComponentsInChildren<MeshRenderer>(true))
                if (mr.name == "screen_l" || mr.name == "screen_c" || mr.name == "screen_r") mr.enabled = false;
            var cl = FindDeep(h, "canvas_l"); var cc = FindDeep(h, "canvas_c"); var cr = FindDeep(h, "canvas_r");
            // v2 (2026-09-21): shallower screens, 1.56 × 0.49 and 1.82 × 0.53 model units (1,024 × 322 and 1,024 × 298 px)
            if (cl != null) BuildLeftScreen(CockpitCanvas(cl, 1.56f, 0.49f, "ScreenL"));
            if (cc != null) BuildCentreScreen(CockpitCanvas(cc, 1.82f, 0.53f, "ScreenC"));
            if (cr != null) BuildRightScreen(CockpitCanvas(cr, 1.56f, 0.49f, "ScreenR"));
            // the buttons: a label on each mount, the indicator mesh's own material to light
            string[] btn = { "laser", "cannon", "lock", "scan" };
            string[] lbl = { "1 · LASER", "2 · CANNON", "Z · LOCK", "R · SCAN" };
            for (int i = 0; i < 4; i++)
            {
                var m = FindDeep(h, "canvas_button_" + btn[i]);
                if (m != null)
                {
                    var c = CockpitCanvas(m, 0.60f, 0.161f, "Btn_" + btn[i], false);   // v2: 0.60 × 0.161 (1,024 × 275 px)
                    _btnText[i] = Ui.Label(c, lbl[i], "mono_semi", 110, Ui.TEXT, TextAnchor.MiddleCenter);
                    Ui.At(_btnText[i].rectTransform, Ui.MID, Ui.MID, Vector2.zero, c.sizeDelta);
                }
                var ind = FindDeep(h, "button_" + btn[i] + "_indicator");
                var imr = ind != null ? ind.GetComponent<MeshRenderer>() : null;
                if (imr != null) { _btnMat[i] = imr.material; _btnMat[i].EnableKeyword("_EMISSION"); }
            }
            // the cabin fill (v2, 2026-09-21): the closed roof and rear keep the sun out, so two modest shadowless point
            // lights on the cockpit layer alone sit on the handoff's mounts, a cool one forward and a warm one aft; they
            // go with the interior root, so they are off whenever it is hidden
            string[] lamps = { "cabin_light_front", "cabin_light_rear" };
            Color[] lampCol = { Data.Hex("#a3c7ec"), Data.Hex("#f0d4ad") };
            for (int i = 0; i < 2; i++)
            {
                var m = FindDeep(h, lamps[i]);
                if (m == null) continue;
                var lg = new GameObject("CabinLight");
                lg.transform.SetParent(m, false);
                var l = lg.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = lampCol[i];
                l.intensity = 0.55f;
                l.range = 5f * Data.SHIP_SCALE;
                l.shadows = LightShadows.None;
                l.cullingMask = 1 << COCKPIT_LAYER;
            }
            if (_cockpitFallback != null) { Object.Destroy(_cockpitFallback.gameObject); _cockpitFallback = null; }
            foreach (var t in h.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = COCKPIT_LAYER;
            var eyeLocal = _eye != null ? transform.InverseTransformPoint(_eye.position) : Vector3.zero;
            cockpitState = "loaded · eye " + (_eye != null ? eyeLocal.ToString("0.0") + " (COCKPIT " + COCKPIT.ToString("0.0") + ")" : "missing") + " · screens " + (cl != null ? "L" : "-") + (cc != null ? "C" : "-") + (cr != null ? "R" : "-");
            Debug.Log("cockpit: " + cockpitState);
        }
        catch (System.Exception e)
        {
            cockpitState = "error " + e.Message;
            Debug.LogWarning("cockpit: " + e);
        }
    }

    /// A world-space canvas on a mount: identity local pose, 1024 px wide, scaled so its width is `w` model units
    /// (the interior's ×3 comes down the hierarchy), an opaque face behind the content unless `face` is off.
    RectTransform CockpitCanvas(Transform mount, float w, float h, string name, bool face = true)
    {
        var go = new GameObject(name);
        go.transform.SetParent(mount, false);
        go.layer = COCKPIT_LAYER;
        var c = go.AddComponent<Canvas>();
        c.renderMode = RenderMode.WorldSpace;
        var rt = go.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(1024f, 1024f * h / w);
        rt.localPosition = Vector3.zero;
        rt.localRotation = Quaternion.identity;
        rt.localScale = Vector3.one * (w / 1024f);
        if (face) Ui.Fill(rt, DASH_BG);
        return rt;
    }

    Text DashText(RectTransform p, string s, string kind, int size, Color c, float x, float y, float w, TextAnchor a = TextAnchor.UpperLeft)
    {
        var t = Ui.Label(p, s, kind, size, c, a);
        Ui.At(t.rectTransform, Ui.TL, Ui.TL, new Vector2(x, -y), new Vector2(w, size * 1.5f));
        return t;
    }

    Ui.SegBar DashBar(RectTransform p, float x, float y, float w, float h)
    {
        var r = Ui.Rect("Bar", p, Ui.TL, Ui.TL, new Vector2(x, -y), new Vector2(w, h));
        var b = r.gameObject.AddComponent<Ui.SegBar>();
        b.raycastTarget = false;
        return b;
    }

    /// The left screen: ship systems. Hull, shield and fuel as bars with a percentage, the hold's slots.
    void BuildLeftScreen(RectTransform c)
    {
        // 1,024 × 322: the title row with the hold on its right, then three tall rows, label, bar, percentage
        DashText(c, "SHIP SYSTEMS", "mono", 30, Ui.CYAN, 40f, 12f, 500f);
        DashText(c, "HOLD", "mono", 26, Ui.MUTED, 600f, 16f, 180f, TextAnchor.UpperRight);
        _dashCargo = DashText(c, "", "mono_semi", 32, Ui.AMBER, 790f, 10f, 194f, TextAnchor.UpperRight);
        _barCargo = DashBar(c, 600f, 58f, 384f, 8f);
        string[] rows = { "HULL", "SHIELD", "FUEL" };
        var bars = new Ui.SegBar[3]; var txt = new Text[3];
        for (int i = 0; i < 3; i++)
        {
            float y = 84f + i * 76f;
            DashText(c, rows[i], "mono", 32, Ui.TEXT, 40f, y, 180f);
            bars[i] = DashBar(c, 230f, y + 12f, 540f, 26f);
            txt[i] = DashText(c, "", "mono_semi", 36, Ui.CYAN, 790f, y - 4f, 194f, TextAnchor.UpperRight);
        }
        _barHull = bars[0]; _barShield = bars[1]; _barFuel = bars[2];
        _dashHull = txt[0]; _dashShield = txt[1]; _dashFuel = txt[2];
    }

    /// The centre screen: flight. The speed large, the throttle, and a radar disc of what is round the ship.
    void BuildCentreScreen(RectTransform c)
    {
        // 1,024 × 298: the speed large on the left, the throttle under it, the radar square on the right
        DashText(c, "FLIGHT", "mono", 30, Ui.CYAN, 40f, 12f, 300f);
        _dashAssist = DashText(c, "", "mono", 24, Ui.HUD_DIM, 280f, 16f, 440f, TextAnchor.UpperRight);
        _dashSpeed = DashText(c, "000", "mono_semi", 130, Ui.TEXT, 40f, 50f, 380f);
        DashText(c, "m/s", "mono", 30, Ui.MUTED, 350f, 134f, 120f);
        DashText(c, "THROTTLE", "mono", 26, Ui.TEXT, 40f, 226f, 200f);
        _barThrottle = DashBar(c, 240f, 232f, 350f, 22f);
        _dashThrottle = DashText(c, "", "mono_semi", 26, Ui.AMBER, 600f, 224f, 120f, TextAnchor.UpperRight);
        // the radar: a square pane, a cross, the ship at the centre, contacts as dots
        _radarPane = Ui.Rect("Radar", c, Ui.TL, Ui.TL, new Vector2(760f, -34f), new Vector2(230f, 230f));
        Ui.Fill(_radarPane, new Color(0.03f, 0.06f, 0.1f, 1f));
        Ui.Fill(Ui.Rect("H", _radarPane, Ui.MID, Ui.MID, Vector2.zero, new Vector2(230f, 2f)), Ui.HUD_FAINT);
        Ui.Fill(Ui.Rect("V", _radarPane, Ui.MID, Ui.MID, Vector2.zero, new Vector2(2f, 230f)), Ui.HUD_FAINT);
        Ui.Fill(Ui.Rect("Ship", _radarPane, Ui.MID, Ui.MID, Vector2.zero, new Vector2(10f, 10f)), Ui.TEXT);
        for (int i = 0; i < _radarDots.Length; i++)
        {
            _radarDots[i] = Ui.Fill(Ui.Rect("Dot", _radarPane, Ui.MID, Ui.MID, Vector2.zero, new Vector2(10f, 10f)), Ui.AMBER);
            _radarDots[i].gameObject.SetActive(false);
        }
    }

    /// The right screen: what the beam is on. A rock in the sights with its integrity and its weak spot (no lock on
    /// rocks); the lock readout for the cargo ship and a raider; the laser's reach against the range.
    void BuildRightScreen(RectTransform c)
    {
        // 1,024 × 322: the name large, one line of figures, two short bars with their labels beside them, the tool line
        DashText(c, "TARGET", "mono", 30, Ui.CYAN, 40f, 12f, 300f);
        _tgtKind = DashText(c, "", "mono", 24, Ui.HUD_DIM, 460f, 16f, 524f, TextAnchor.UpperRight);
        _tgtName = DashText(c, "No target", "mono_semi", 48, Ui.AMBER, 40f, 48f, 944f);
        _tgtRows = DashText(c, "", "mono", 30, Ui.TEXT, 40f, 116f, 944f);
        _tgtHpLbl = DashText(c, "INTEGRITY", "mono", 26, Ui.TEXT, 40f, 164f, 300f);
        _tgtHp = DashBar(c, 350f, 170f, 634f, 24f);
        _tgtWsLbl = DashText(c, "WEAK SPOT", "mono", 26, Ui.TEXT, 40f, 210f, 300f);
        _tgtWs = DashBar(c, 350f, 216f, 634f, 20f);
        _tgtTool = DashText(c, "", "mono", 30, Ui.CYAN, 40f, 262f, 944f);
    }

    /// The screens and the buttons, ten times a second while the cockpit view is on.
    void TickCockpit()
    {
        if (++_dashFrame % 6 != 0) return;
        if (_barHull != null)
        {
            float hullMax = Mathf.Max(1f, State.Stat("hull").hp), shMax = Mathf.Max(1f, State.ShieldMax), tank = Mathf.Max(1f, State.Stat("tank").cap);
            float hk = State.hull / hullMax, sk = State.shield / shMax, fk = State.fuel / tank;
            _barHull.Set(hk, hk < 0.25f ? Ui.RED : Ui.CYAN); _dashHull.text = Mathf.RoundToInt(hk * 100f) + "%";
            _barShield.Set(sk, sk <= 0f ? Ui.RED : Ui.CYAN); _dashShield.text = Mathf.RoundToInt(sk * 100f) + "%";
            _barFuel.Set(fk, fk < 0.25f ? Ui.RED : Ui.CYAN); _dashFuel.text = Mathf.RoundToInt(fk * 100f) + "%";
            int us = State.UsedSlots(), ns = Mathf.Max(1, State.CargoSlots());
            _barCargo.Set(us / (float)ns, us >= ns ? Ui.RED : Ui.AMBER); _dashCargo.text = us + " / " + ns;
        }
        if (_dashSpeed != null)
        {
            _dashSpeed.text = Mathf.RoundToInt(Speed * Data.METRE).ToString("000");
            _barThrottle.Set(throttle, afterburning ? Ui.RED : Ui.AMBER);
            _dashThrottle.text = Mathf.RoundToInt(throttle * 100f) + "%";
            _dashAssist.text = drifting ? "DRIFT" : afterburning ? "AFTERBURNER" : lockKind != "" && lockKind != "rock" ? "LOCK STEERING" : "MANUAL";
            // the radar: raiders red, pinged rocks amber, the cargo ship cyan, within the scanner's range, forward up
            float R = Mathf.Max(1f, State.Stat("scanner").range);
            var inv = Quaternion.Inverse(transform.rotation);
            int n = 0;
            System.Action<Vector3, Color, float> dot = (p, col, size) =>
            {
                if (n >= _radarDots.Length) return;
                var l = inv * (p - TruePos);
                var xy = new Vector2(l.x, l.z) / R * 105f;   // the v2 pane is 230 px square
                if (xy.magnitude > 110f) return;
                var d = _radarDots[n++];
                d.gameObject.SetActive(true);
                d.rectTransform.anchoredPosition = xy;
                d.rectTransform.sizeDelta = new Vector2(size, size);
                d.color = col;
            };
            if (carrier != null) dot(carrier.truePos, Ui.CYAN, 14f);
            if (game.raiders != null) foreach (var r in game.raiders.raiders) if (!r.dead) dot(r.pos, r.team == 0 ? Hud.ALLY : Ui.RED, 10f);   // a wingman blue (2026-09-21)
            if (game.raiders != null) foreach (var k in game.raiders.rockets) if (k.hostile) dot(k.pos, Ui.RED, 6f);
            foreach (var m in belt.Marked(State.time, TruePos, 12)) dot(belt.RockPos(m.id), belt.ore[m.id] >= 0 ? Data.ORES[belt.ore[m.id]].color : Ui.MUTED, 8f);
            for (int i = n; i < _radarDots.Length; i++) if (_radarDots[i].gameObject.activeSelf) _radarDots[i].gameObject.SetActive(false);
        }
        if (_tgtName != null)
        {
            float reach = State.Stat("range").reach;
            bool rockUp = false, wsUp = false;
            if (lockKind == "raider" && lockRaider != null && !lockRaider.dead)
            {
                _tgtKind.text = "LOCKED";
                _tgtName.text = "Pirate raider";
                float rd = Mathf.Max(0f, (lockRaider.pos - LaserOrigin()).magnitude - Raiders.RADIUS);
                _tgtRows.text = "RANGE " + Data.Fm(rd) + " m · SHIELD " + Mathf.CeilToInt(Mathf.Max(0f, lockRaider.shield)) + " · " + (lockRaider.state == "attack" ? "HOSTILE" : "IDLE");
                _tgtHpLbl.text = "RAIDER HULL"; _tgtHp.Set(lockRaider.hp / Mathf.Max(1f, lockRaider.maxHp), Ui.RED); rockUp = true;
                _tgtTool.text = weapon == "gun" ? "AUTOCANNON · the nose follows the lock" : weapon == "rocket" ? "SEEKER ROCKETS · " + State.RocketsAboard + " aboard" : "MINING LASER · 2 for the autocannon";
            }
            else if (lockKind == "station" && carrier != null)
            {
                _tgtKind.text = "LOCKED";
                _tgtName.text = "Cargo ship";
                _tgtRows.text = "RANGE " + Data.Fm(lockDist) + " m · " + CargoShip.BayName(carrier.NearestSide(TruePos)).ToUpperInvariant() + (lockDist < Data.DOCK_RANGE ? " · H DOCKS" : "");
                _tgtTool.text = "LOCK STEERING · Z releases";
            }
            else if (target >= 0 && target < belt.count && belt.alive[target])
            {
                int i = target;
                float td = Mathf.Max(0f, (belt.RockPos(i) - LaserOrigin()).magnitude - belt.radius[i]);
                _tgtKind.text = belt.ore[i] >= 0 ? "ORE · " + Data.ORES[belt.ore[i]].name.ToUpperInvariant() : "BARREN";
                _tgtName.text = (belt.ore[i] < 0 ? "Barren" : Data.ORES[belt.ore[i]].name) + " rock";
                _tgtRows.text = Belt.CLS_NAME[belt.cls[i]].ToUpperInvariant() + " · RANGE " + Data.Fm(td) + " m";
                _tgtHpLbl.text = "ROCK INTEGRITY"; _tgtHp.Set(belt.hp[i] / Mathf.Max(1f, belt.hpMax[i]), Ui.AMBER); rockUp = true;
                if (wsRock == i) { _tgtWs.Set(wsCharge, wsHit ? Ui.TEXT : Ui.CYAN); _tgtWsLbl.text = wsHit ? "WEAK SPOT " + Mathf.RoundToInt(wsCharge * 100f) + "%" : "WEAK SPOT"; wsUp = true; }
                bool canCut = belt.ore[i] < 0 || Data.ORES[belt.ore[i]].unlock <= State.up["laser"] + 1;
                _tgtTool.text = !canCut ? "MINING LASER · needs Lv" + Data.ORES[belt.ore[i]].unlock : td <= reach ? (laserOn ? "MINING LASER · CUTTING" : "MINING LASER · IN RANGE") : "MINING LASER · OUT OF RANGE";
            }
            else
            {
                _tgtKind.text = "";
                _tgtName.text = "No target";
                _tgtRows.text = "Put the crosshair on a rock";
                _tgtTool.text = "MINING LASER · " + Data.Fm(reach) + " m reach";
            }
            _tgtHpLbl.gameObject.SetActive(rockUp); _tgtHp.gameObject.SetActive(rockUp);
            _tgtWsLbl.gameObject.SetActive(wsUp); _tgtWs.gameObject.SetActive(wsUp);
        }
        // the buttons: the indicators lit with the state, the cannon's label following the weapon
        if (_btnMat[0] != null) _btnMat[0].SetColor("emissiveFactor", weapon == "laser" ? BTN_AMBER : BTN_OFF);
        if (_btnMat[1] != null) _btnMat[1].SetColor("emissiveFactor", weapon == "laser" ? BTN_OFF : BTN_AMBER);
        if (_btnText[1] != null) _btnText[1].text = weapon == "rocket" ? "3 · ROCKETS" : "2 · CANNON";
        if (_btnMat[2] != null) _btnMat[2].SetColor("emissiveFactor", lockKind != "" ? BTN_AMBER : BTN_CYAN_DIM);
        if (_btnMat[3] != null) _btnMat[3].SetColor("emissiveFactor", PulseVisible ? BTN_CYAN : radarCd > 0f ? BTN_OFF : BTN_CYAN_DIM);
    }

    /// The primitive frame from 2026-09-20, kept as the stand-in until the model lands: a few dark bars round the
    /// pilot's eye and an amber instrument strip, at the cockpit point.
    void BuildCockpitFallback(Transform parent)
    {
        float s = Data.SHIP_SCALE;
        var root = new GameObject("Frame");
        root.transform.SetParent(parent, false);
        root.transform.localPosition = COCKPIT;
        _cockpitFallback = root.transform;
        var dark = new Material(Game.Sh("Standard"));
        dark.color = new Color(0.09f, 0.1f, 0.12f);
        dark.SetFloat("_Metallic", 0.3f);
        dark.SetFloat("_Glossiness", 0.35f);
        var strip = new Material(Game.Sh("Standard"));
        strip.color = new Color(0.9f, 0.6f, 0.2f);
        strip.EnableKeyword("_EMISSION");
        strip.SetColor("_EmissionColor", new Color(1f, 0.65f, 0.25f) * 1.6f);
        System.Action<Vector3, Vector3, Vector3, Material, string> part = (at, size, euler, m, name) =>
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.Destroy(go.GetComponent<Collider>());
            go.name = name;
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = at * s;
            go.transform.localRotation = Quaternion.Euler(euler);
            go.transform.localScale = size * s;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        };
        part(new Vector3(0f, -1.5f, 2.4f), new Vector3(6.4f, 0.5f, 1.9f), new Vector3(-18f, 0f, 0f), dark, "Dash");
        part(new Vector3(0f, -1.18f, 2.05f), new Vector3(3.6f, 0.06f, 0.5f), new Vector3(-18f, 0f, 0f), strip, "Instruments");
        part(new Vector3(-2.7f, 0.4f, 2.5f), new Vector3(0.2f, 3.6f, 0.2f), new Vector3(0f, 0f, -14f), dark, "PillarL");
        part(new Vector3(2.7f, 0.4f, 2.5f), new Vector3(0.2f, 3.6f, 0.2f), new Vector3(0f, 0f, 14f), dark, "PillarR");
        part(new Vector3(0f, 1.95f, 2.4f), new Vector3(5.4f, 0.16f, 0.2f), Vector3.zero, dark, "TopBar");
        part(new Vector3(-3.3f, -0.9f, 0.8f), new Vector3(0.24f, 0.24f, 3.8f), Vector3.zero, dark, "SillL");
        part(new Vector3(3.3f, -0.9f, 0.8f), new Vector3(0.24f, 0.24f, 3.8f), Vector3.zero, dark, "SillR");
        foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = COCKPIT_LAYER;
    }

    /// Every part under the ship onto HULL_LAYER, but the laser's line (drawn from the cockpit too) and the cockpit frame.
    void ApplyLayers()
    {
        foreach (var t in GetComponentsInChildren<Transform>(true))
        {
            if (t == transform || t.name == "Laser") continue;
            if (_cockpitFrame != null && (t == _cockpitFrame || t.IsChildOf(_cockpitFrame))) continue;
            t.gameObject.layer = HULL_LAYER;
        }
        if (_cockpitFrame != null) foreach (var t in _cockpitFrame.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = COCKPIT_LAYER;
    }

    /// The camera's culling for the view: in the cockpit the hull is dropped and the frame drawn; outside, the reverse.
    void SetCockpitCulling(bool on)
    {
        if (cam == null) return;
        if (_baseMask == -1 && !_cockpitCulled) _baseMask = cam.cullingMask;
        if (on && ++_layerFrame % 120 == 1) ApplyLayers();   // the fitting variants and the model arrive after boot
        if (on == _cockpitCulled && _cockpitFrame != null && _cockpitFrame.gameObject.activeSelf == on) return;
        _cockpitCulled = on;
        cam.cullingMask = on ? (_baseMask & ~(1 << HULL_LAYER)) | (1 << COCKPIT_LAYER) : _baseMask & ~(1 << COCKPIT_LAYER);
        if (_cockpitFrame != null) _cockpitFrame.gameObject.SetActive(on);
    }

    /// The cockpit camera: at the pilot's eye, rigid to the hull, the free look turning the head.
    void CockpitPose(out Vector3 camPos, out Vector3 look, out Vector3 up)
    {
        var q = transform.rotation * Quaternion.AngleAxis(lookYaw * Mathf.Rad2Deg, Vector3.up) * Quaternion.AngleAxis(lookPitch * Mathf.Rad2Deg + COCKPIT_TILT, Vector3.right);
        camPos = _eye != null ? _eye.position : transform.TransformPoint(COCKPIT);   // the model's eye empty once it has landed
        look = camPos + q * Vector3.forward * 200f;
        up = q * Vector3.up;
    }

    /// The chase camera's place, look point and up from the smoothed heading, the turn lean and the free look. With the
    /// cockpit view on it is the cockpit's pose instead, so the cutscene blends that end on the chase camera land there.
    void ChasePose(out Vector3 camPos, out Vector3 look, out Vector3 up)
    {
        if (Cockpit) { CockpitPose(out camPos, out look, out up); return; }
        float s = Data.SHIP_SCALE;
        var lq = _camQ * Quaternion.AngleAxis(lookYaw * Mathf.Rad2Deg, Vector3.up) * Quaternion.AngleAxis(lookPitch * Mathf.Rad2Deg, Vector3.right);
        var f = lq * Vector3.forward;
        var u = lq * Vector3.up;
        var r = lq * Vector3.right;
        float bank = (-camYaw * 14f - camRoll * 7f) * Mathf.Deg2Rad;
        u = (Mathf.Cos(bank) * u + Mathf.Sin(bank) * r).normalized;   // the bank: tip the up vector about the view axis
        camPos = transform.position - f * 88f * s + u * 30f * s - r * camYaw * 30f * s - u * camPitch * 18f * s;
        look = transform.position + f * 140f * s + u * 10f * s + r * camYaw * 60f * s + u * camPitch * 40f * s;
        up = u;
    }

    /// The departure cutscene's cameras (2026-09-17). Four shots in the carrier's frame, cut on the path's progress:
    /// low by the pad as the ship lifts, a slow push in (to 31%); up by the ceiling leading the ship along the deck
    /// and held at the mouth's edge as it passes beneath (to 60%, the mouth); outside the hull off the mouth, the ship
    /// coming out through the field and sweeping past; then over the last 1.5 s the camera swings in behind it onto the
    /// chase position, lens widening to the flight lens, so the hand-over at DEPART_DUR is seamless. Hard cuts between
    /// the first three; the last is one move.
    void DepartureCamera(float dt)
    {
        var C = cut;
        int b = C.side;
        float t = C.t;
        var up = carrier.Dir(Vector3.up);
        float kq = 1f - Mathf.Exp(-7f * dt);
        _camQ = Quaternion.Slerp(_camQ, transform.rotation, kq);
        camYaw = Mathf.Lerp(camYaw, 0f, kq);
        camPitch = Mathf.Lerp(camPitch, 0f, kq);
        camRoll = Mathf.Lerp(camRoll, 0f, kq);
        lookYaw = 0f;
        lookPitch = 0f;
        var shipL = carrier.ToLocalTrue(TruePos);
        if (C.u < 0.31f)
        {
            // low by the pad, wide, a slow push in as the ship lifts
            float w = Mathf.Clamp01(C.u / 0.31f);
            CineShot(new Vector3(-320f + 50f * w, -62f + 10f * w, b * (400f + 70f * w)), transform.position + up * 10f, up, 54f);
            return;
        }
        if (C.u < 0.6f)
        {
            // up by the ceiling, leading the ship along the deck by 260 u, held at the mouth's edge so it passes beneath
            float lead = Mathf.Min(Mathf.Abs(shipL.z) + 260f, CargoShip.BAY_Z_OUT - 20f);
            CineShot(new Vector3(170f, 104f, b * lead), transform.position + up * 4f, up, 48f);
            return;
        }
        Vector3 chasePos, chaseLook, chaseUp;
        ChasePose(out chasePos, out chaseLook, out chaseUp);
        var shotPos = carrier.ToTrue(new Vector3(720f, 250f, b * 1650f)) - game.worldOffset;
        var shotLook = transform.position + up * 6f;
        float blend = Mathf.Clamp01((t - (C.dur - 1.5f)) / 1.5f);
        float e = blend * blend * (3f - 2f * blend);
        var cp = Vector3.Lerp(shotPos, chasePos, e);
        var lookP = Vector3.Lerp(shotLook, chaseLook, e);
        var upV = Vector3.Lerp(up, chaseUp, e).normalized;
        cam.transform.position = cp;
        cam.transform.rotation = Quaternion.LookRotation(lookP - cp, upV);
        _fov = Mathf.Lerp(42f, FOV, e);
        cam.fieldOfView = _fov;
    }

    /// The docking cutscene's cameras (2026-09-18). Outside, the chase camera slides over the first 1.5 s onto a mount
    /// out along the approach, off to the side, so the ship comes past it and the hull swings into frame as it enters;
    /// a hard cut as it comes through the field to a camera up by the ceiling leading it down the deck by 260 u, the
    /// ship coming at it; then, for the touchdown, low by the pad on the hangar camera's side, one move that ends on
    /// the hangar camera's first pose (HangarCamera at hangarT 0), so the docked view carries on with no cut.
    void DockingCamera(float dt)
    {
        var C = cut;
        var up = carrier.Dir(Vector3.up);
        float kq = 1f - Mathf.Exp(-7f * dt);
        _camQ = Quaternion.Slerp(_camQ, transform.rotation, kq);
        camYaw = Mathf.Lerp(camYaw, 0f, kq);
        camPitch = Mathf.Lerp(camPitch, 0f, kq);
        camRoll = Mathf.Lerp(camRoll, 0f, kq);
        lookYaw = 0f;
        lookPitch = 0f;
        var shipL = carrier.ToLocalTrue(TruePos);
        bool inside = Mathf.Abs(shipL.z) < CargoShip.BAY_Z_OUT;
        if (C.phase == "fly" && !inside)
        {
            Vector3 chasePos, chaseLook, chaseUp;
            ChasePose(out chasePos, out chaseLook, out chaseUp);
            var mountPos = carrier.ToTrue(new Vector3(560f, 180f, C.entry * 2300f)) - game.worldOffset;
            float bl = Mathf.Clamp01(C.t / 1.5f);
            float e = bl * bl * (3f - 2f * bl);
            var cp = Vector3.Lerp(chasePos, mountPos, e);
            var lookP = Vector3.Lerp(chaseLook, transform.position + up * 6f, e);
            var upV = Vector3.Lerp(chaseUp, up, e).normalized;
            cam.transform.position = cp;
            cam.transform.rotation = Quaternion.LookRotation(lookP - cp, upV);
            _fov = Mathf.Lerp(FOV, 44f, e);
            cam.fieldOfView = _fov;
            return;
        }
        float toPad = Mathf.Abs(shipL.z - C.park.z);   // how far along the deck the ship still has to come
        if (C.phase == "fly" && toPad > 150f)
        {
            // up by the ceiling, leading the ship down the deck by 260 u, so it comes at the camera and stays close
            float zc = shipL.z + C.side * 260f;
            if (Mathf.Abs(zc) > CargoShip.BAY_Z_OUT - 20f) zc = C.side * (CargoShip.BAY_Z_OUT - 20f);
            CineShot(new Vector3(170f, 104f, zc), transform.position + up * 4f, up, 48f);
            return;
        }
        // the touchdown: low by the pad, ending on the hangar camera's first pose
        var park = C.park;
        var lowL = new Vector3(320f, park.y + 20f, park.z - C.side * 140f);   // the hangar camera's side, so the move never crosses the ship
        var endL = new Vector3(190f, park.y + 56f, park.z);
        float st = C.phase == "settle" ? Mathf.Clamp01(C.pt / 1.05f) : 0f;
        float e2 = st * st * (3f - 2f * st);
        CineShot(Vector3.Lerp(lowL, endL, e2), transform.position + carrier.Dir(new Vector3(0f, 6f, 0f)), up, Mathf.Lerp(50f, FOV, e2));
    }

    /// A cutscene camera fixed in the carrier's frame, looking at a scene point, with its own lens.
    void CineShot(Vector3 local, Vector3 lookAt, Vector3 up, float fov)
    {
        var cp = carrier.ToTrue(local) - game.worldOffset;
        cam.transform.position = cp;
        cam.transform.rotation = Quaternion.LookRotation(lookAt - cp, up);
        _fov = fov;
        cam.fieldOfView = fov;
    }

    /// A camera fixed in the carrier's frame (offsets along nose, up, side), looking at a point ahead of it.
    void CarrierShot(Vector3 offset, Vector3 lookAhead)
    {
        var cp = carrier.ToTrue(offset) - game.worldOffset;
        cam.transform.position = cp;
        cam.transform.rotation = Quaternion.LookRotation(carrier.ToTrue(lookAhead) - game.worldOffset - cp, Vector3.up);
        _camQ = transform.rotation;
    }

    /// Holding station: a slow swing round the carrier with the colony beyond it (the HTML's holding shot).
    void HoldingCamera(float dt)
    {
        hangarT += dt;
        var f = HoldFwd();
        var r = HoldSide();
        var c = carrier.transform.position;
        var cp = c - f * 15500f + r * (7000f + Mathf.Sin(hangarT * 0.04f) * 3500f) + new Vector3(0, 7000, 0);
        cam.transform.position = cp;
        cam.transform.rotation = Quaternion.LookRotation(c + f * 22000f + new Vector3(0, -11000, 0) - cp, Vector3.up);
        _camQ = transform.rotation;
    }

    /// The floating origin moved: the camera keeps its place relative to the ship.
    public void OnShift(Vector3 delta)
    {
        cam.transform.position -= delta;
        _prevPos -= delta;
    }
}

/// A sprite that always faces the camera (the browser's billboarded sprites).
public class FaceCamera : MonoBehaviour
{
    public float roll;   // degrees about the view axis, for billboards that should not all sit the same way
    void LateUpdate()
    {
        var cam = Camera.main;
        if (cam != null) transform.rotation = roll != 0f ? cam.transform.rotation * Quaternion.AngleAxis(roll, Vector3.forward) : cam.transform.rotation;
    }
}
