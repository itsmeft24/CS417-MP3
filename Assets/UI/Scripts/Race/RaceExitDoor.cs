using System;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// The door that rises in the center of Shibuya Crossing when the timed race ends.
/// Built entirely from code (no assets): a dark stone frame with glowing cursed-purple trim, a pulsing
/// portal surface, rising embers, a swirl inside the doorway, a burst on arrival, and two lights -
/// a bright glow at the door plus a wide, soft light that tints the surrounding crossing.
///
/// Not interactable yet: <see cref="interactable"/> is false and <see cref="PlayerEntered"/> never fires.
/// Hook teleportation up later by enabling it and handling the event.
/// </summary>
public class RaceExitDoor : MonoBehaviour
{
    public static RaceExitDoor Instance { get; private set; }

    [Tooltip("When true, touching or walking into the portal raises PlayerEntered.")]
    public bool interactable = true;

    /// <summary>Raised when the player walks into the portal while <see cref="interactable"/> is true.</summary>
    public event Action PlayerEntered;

    private bool _entered;

    // Dimensions in real-world meters (multiplied by world scale).
    private const float OpeningWidth = 2.0f;
    private const float OpeningHeight = 3.4f;
    private const float PostThickness = 0.32f;
    private const float FrameDepth = 0.45f;
    private const float RiseSeconds = 1.6f;

    private static readonly Color CursedPurple = new Color(0.62f, 0.22f, 1f, 1f);
    private static readonly Color PortalCore = new Color(0.20f, 0.04f, 0.42f, 1f);
    private static readonly Color PortalBright = new Color(0.85f, 0.55f, 1f, 1f);

    private float _worldScale = 1f;
    private float _age;
    private Transform _body;
    private Material _portalMat;
    private Material _trimMat;
    private Light _doorLight;
    private Light _ambientLight;
    private Light _flashLight;
    private ParticleSystem _burst;
    private bool _burstPlayed;

    private float _doorLightIntensity;
    private float _ambientLightIntensity;
    private float _flashIntensity;

    // ------------------------------------------------------------------ creation

    public static RaceExitDoor Spawn(Vector3 groundCenter, Vector3 facing, float worldScale)
    {
        if (Instance != null)
            return Instance;

        var go = new GameObject("Race Exit Door");
        go.transform.position = groundCenter;
        facing.y = 0f;
        go.transform.rotation = Quaternion.LookRotation(facing.sqrMagnitude > 0.0001f ? facing.normalized : Vector3.forward, Vector3.up);

        var door = go.AddComponent<RaceExitDoor>();
        door._worldScale = Mathf.Max(0.0001f, worldScale);
        door.Build();
        return door;
    }

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (_portalMat != null) Destroy(_portalMat);
        if (_trimMat != null) Destroy(_trimMat);
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => Instance = null;

    private void Build()
    {
        float s = _worldScale;

        // Everything that rises out of the ground lives under _body.
        _body = new GameObject("Body").transform;
        _body.SetParent(transform, false);

        Material stone = CreateLitMaterial(new Color(0.07f, 0.06f, 0.09f, 1f), 0.35f);
        _trimMat = CreateUnlitMaterial(CursedPurple * 2.2f);
        _portalMat = CreateUnlitMaterial(PortalCore);

        float halfW = OpeningWidth * 0.5f;
        float postX = halfW + PostThickness * 0.5f;
        float lintelW = OpeningWidth + PostThickness * 2f + 0.5f;

        // Base step
        Box("Step", new Vector3(0f, 0.06f, 0f), new Vector3(lintelW + 0.6f, 0.12f, FrameDepth * 3f), stone, true);
        // Posts
        Box("Post_L", new Vector3(-postX, OpeningHeight * 0.5f, 0f), new Vector3(PostThickness, OpeningHeight, FrameDepth), stone, true);
        Box("Post_R", new Vector3(postX, OpeningHeight * 0.5f, 0f), new Vector3(PostThickness, OpeningHeight, FrameDepth), stone, true);
        // Lintel + cap
        Box("Lintel", new Vector3(0f, OpeningHeight + 0.18f, 0f), new Vector3(lintelW, 0.36f, FrameDepth * 1.1f), stone, true);
        Box("Cap", new Vector3(0f, OpeningHeight + 0.42f, 0f), new Vector3(lintelW + 0.35f, 0.12f, FrameDepth * 1.3f), stone, false);

        // Glowing trim around the opening (both faces)
        for (int side = -1; side <= 1; side += 2)
        {
            float z = side * (FrameDepth * 0.5f + 0.01f);
            Box("Trim_L", new Vector3(-halfW - 0.02f, OpeningHeight * 0.5f, z), new Vector3(0.05f, OpeningHeight, 0.02f), _trimMat, false);
            Box("Trim_R", new Vector3(halfW + 0.02f, OpeningHeight * 0.5f, z), new Vector3(0.05f, OpeningHeight, 0.02f), _trimMat, false);
            Box("Trim_Top", new Vector3(0f, OpeningHeight + 0.02f, z), new Vector3(OpeningWidth + 0.09f, 0.05f, 0.02f), _trimMat, false);
            Box("Trim_Step", new Vector3(0f, 0.125f, z * 2.6f), new Vector3(lintelW + 0.4f, 0.03f, 0.03f), _trimMat, false);
        }

        // Portal surface (two quads so it shows from both sides)
        Quad("Portal_Front", new Vector3(0f, OpeningHeight * 0.5f, 0f), new Vector2(OpeningWidth, OpeningHeight), 0f);
        Quad("Portal_Back", new Vector3(0f, OpeningHeight * 0.5f, 0f), new Vector2(OpeningWidth, OpeningHeight), 180f);

        // Future teleport trigger
        var trigger = new GameObject("PortalTrigger");
        trigger.transform.SetParent(_body, false);
        trigger.transform.localPosition = new Vector3(0f, OpeningHeight * 0.5f, 0f) * s;
        var box = trigger.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.size = new Vector3(OpeningWidth, OpeningHeight, 0.6f) * s;
        trigger.AddComponent<RaceExitDoorTrigger>().door = this;

        // Lights. URP lights fall off with distance squared, so intensities scale with worldScale^2.
        _doorLight = CreateLight("DoorGlow", new Vector3(0f, OpeningHeight * 0.55f, 0f), CursedPurple, 9f, out _doorLightIntensity, 6f);
        _ambientLight = CreateLight("CrossingAmbient", new Vector3(0f, 6f, 0f), new Color(0.55f, 0.35f, 1f), 40f, out _ambientLightIntensity, 30f);
        _flashLight = CreateLight("ArrivalFlash", new Vector3(0f, 1.5f, 0f), PortalBright, 25f, out _flashIntensity, 120f);

        // Effects
        CreateEmbers();
        CreateSwirl();
        _burst = CreateBurst();

        _body.localScale = new Vector3(1f, 0.001f, 1f);
        _body.localPosition = Vector3.zero;
        ApplyLights(0f);
    }

    // ------------------------------------------------------------------ animation

    private void Update()
    {
        float dt = Time.deltaTime;
        _age += dt;

        // Rise out of the ground with an overshoot
        float t = Mathf.Clamp01(_age / RiseSeconds);
        float eased = 1f - Mathf.Pow(1f - t, 3f);
        float overshoot = t < 1f ? Mathf.Sin(t * Mathf.PI) * 0.06f : 0f;
        _body.localScale = new Vector3(1f, Mathf.Max(0.001f, eased + overshoot), 1f);

        if (_burst != null && !_burstPlayed && _age >= RiseSeconds)
        {
            _burstPlayed = true;
            _burst.Play();
        }

        ApplyLights(t);

        // Portal: slow breathing pulse between deep core and bright violet
        if (_portalMat != null)
        {
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 1.7f);
            float shimmer = 0.5f + 0.5f * Mathf.Sin(Time.time * 6.3f + 1.3f);
            Color c = Color.Lerp(PortalCore, PortalBright, 0.25f + 0.35f * pulse + 0.1f * shimmer) * (1f + 0.8f * t);
            SetColor(_portalMat, c);
        }
        if (_trimMat != null)
            SetColor(_trimMat, CursedPurple * (1.8f + 0.8f * Mathf.Sin(Time.time * 2.4f)));

        // Proximity fallback so VR players without a Rigidbody collider still trigger the portal on touch
        if (interactable && !_entered && _age >= RiseSeconds)
        {
            Vector3 playerPos = Vector3.zero;
            bool hasPlayer = false;
            if (PlayerLocomotion.Active != null)
            {
                playerPos = PlayerLocomotion.Active.WorldCenter;
                hasPlayer = true;
            }
            else if (Camera.main != null)
            {
                playerPos = Camera.main.transform.position;
                hasPlayer = true;
            }

            if (hasPlayer)
            {
                Vector3 delta = playerPos - transform.position;
                delta.y = 0f;
                float touchDist = (OpeningWidth * 0.65f) * _worldScale;
                if (delta.sqrMagnitude <= touchDist * touchDist)
                    TriggerEntered();
            }
        }
    }

    private void ApplyLights(float rise01)
    {
        float flicker = 0.9f + 0.1f * Mathf.PerlinNoise(Time.time * 3f, 0.37f);
        if (_doorLight != null) _doorLight.intensity = _doorLightIntensity * rise01 * flicker;
        if (_ambientLight != null) _ambientLight.intensity = _ambientLightIntensity * rise01;

        // Bright flash when the door lands, fading over ~1.2 s
        if (_flashLight != null)
        {
            float since = _age - RiseSeconds;
            float k = since < 0f ? rise01 * 0.3f : Mathf.Clamp01(1f - since / 1.2f);
            _flashLight.intensity = _flashIntensity * k * k;
            _flashLight.enabled = k > 0.001f;
        }
    }

    // ------------------------------------------------------------------ trigger (future teleport)

    internal void HandleTriggerEnter(Collider other)
    {
        if (!interactable || _entered || _age < RiseSeconds || other == null)
            return;
        if (other.GetComponentInParent<PlayerStats>() == null && other.GetComponentInParent<Unity.XR.CoreUtils.XROrigin>() == null)
            return;
        TriggerEntered();
    }

    private void TriggerEntered()
    {
        if (_entered)
            return;
        _entered = true;
        PlayerEntered?.Invoke();
    }

    // ------------------------------------------------------------------ builders

    private GameObject Box(string name, Vector3 localPosMeters, Vector3 sizeMeters, Material mat, bool keepCollider)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(_body, false);
        go.transform.localPosition = localPosMeters * _worldScale;
        go.transform.localScale = sizeMeters * _worldScale;
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = mat == _trimMat ? ShadowCastingMode.Off : ShadowCastingMode.On;
        if (!keepCollider)
            Destroy(go.GetComponent<Collider>());
        return go;
    }

    private void Quad(string name, Vector3 localPosMeters, Vector2 sizeMeters, float yaw)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
        go.name = name;
        go.transform.SetParent(_body, false);
        go.transform.localPosition = localPosMeters * _worldScale;
        go.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        go.transform.localScale = new Vector3(sizeMeters.x, sizeMeters.y, 1f) * _worldScale;
        var r = go.GetComponent<Renderer>();
        r.sharedMaterial = _portalMat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        Destroy(go.GetComponent<Collider>());
    }

    private Light CreateLight(string name, Vector3 localPosMeters, Color color, float rangeMeters, out float intensity, float baseIntensity)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = localPosMeters * _worldScale;
        Light l = go.AddComponent<Light>();
        l.type = LightType.Point;
        l.color = color;
        l.range = rangeMeters * _worldScale;
        l.shadows = LightShadows.None;
        intensity = baseIntensity * _worldScale * _worldScale;
        l.intensity = 0f;
        return l;
    }

    private static Material CreateLitMaterial(Color color, float smoothness)
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh) { name = "M_ExitDoor_Stone_Runtime" };
        SetColor(m, color);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    private static Material CreateUnlitMaterial(Color color)
    {
        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        var m = new Material(sh) { name = "M_ExitDoor_Glow_Runtime" };
        SetColor(m, color);
        return m;
    }

    private static void SetColor(Material m, Color c)
    {
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
    }

    // ------------------------------------------------------------------ particles

    private static Material _particleMat;
    private static Texture2D _softDot;

    private static Material ParticleMaterial()
    {
        if (_particleMat != null)
            return _particleMat;

        if (_softDot == null)
        {
            const int n = 32;
            _softDot = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "T_SoftDot_Runtime" };
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float dx = (x + 0.5f) / n * 2f - 1f;
                float dy = (y + 0.5f) / n * 2f - 1f;
                float a = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                _softDot.SetPixel(x, y, new Color(1f, 1f, 1f, a * a));
            }
            _softDot.Apply();
        }

        Shader sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Particles/Unlit");
        _particleMat = new Material(sh) { name = "M_ExitDoor_Particles_Runtime", mainTexture = _softDot };
        return _particleMat;
    }

    private ParticleSystem NewSystem(string name, Vector3 localPosMeters, Transform parent)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPosMeters * _worldScale;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.sharedMaterial = ParticleMaterial();
        r.shadowCastingMode = ShadowCastingMode.Off;
        return ps;
    }

    private void CreateEmbers()
    {
        float s = _worldScale;
        ParticleSystem ps = NewSystem("Embers", new Vector3(0f, 0.15f, 0f), transform);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(2.5f, 4.5f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f * s, 0.9f * s);
        main.startSize = new ParticleSystem.MinMaxCurve(0.03f * s, 0.09f * s);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.8f, 0.45f, 1f, 0.9f), new Color(0.4f, 0.85f, 1f, 0.8f));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 300;
        main.gravityModifier = -0.02f;

        var emission = ps.emission;
        emission.rateOverTime = 45f;

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(OpeningWidth + 1.4f, 0.1f, 1.6f) * s;
        shape.rotation = new Vector3(-90f, 0f, 0f); // emit upward

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(PortalBright, 0f), new GradientColorKey(CursedPurple, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.15f), new GradientAlphaKey(0f, 1f) });
        col.color = g;

        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.25f * s;
        noise.frequency = 0.6f;

        ps.Play();
    }

    private void CreateSwirl()
    {
        float s = _worldScale;
        ParticleSystem ps = NewSystem("PortalSwirl", new Vector3(0f, OpeningHeight * 0.5f, 0f), _body);
        var main = ps.main;
        main.loop = true;
        main.startLifetime = 2.2f;
        main.startSpeed = 0f;
        main.startSize = new ParticleSystem.MinMaxCurve(0.04f * s, 0.12f * s);
        main.startColor = new ParticleSystem.MinMaxGradient(PortalBright, new Color(0.5f, 0.9f, 1f, 1f));
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        main.maxParticles = 250;

        var emission = ps.emission;
        emission.rateOverTime = 70f;

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Circle;
        shape.radius = OpeningWidth * 0.45f * s;
        shape.scale = new Vector3(1f, OpeningHeight / OpeningWidth, 1f); // stretch the ring to fill the doorway

        var vel = ps.velocityOverLifetime;
        vel.enabled = true;
        vel.space = ParticleSystemSimulationSpace.Local;
        vel.orbitalZ = new ParticleSystem.MinMaxCurve(1.6f);
        vel.radial = new ParticleSystem.MinMaxCurve(-0.25f * s);

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(CursedPurple, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.9f, 0.3f), new GradientAlphaKey(0f, 1f) });
        col.color = g;

        ps.Play();
    }

    private ParticleSystem CreateBurst()
    {
        float s = _worldScale;
        ParticleSystem ps = NewSystem("ArrivalBurst", new Vector3(0f, 0.3f, 0f), transform);
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.duration = 0.5f;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.6f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(3f * s, 7f * s);
        main.startSize = new ParticleSystem.MinMaxCurve(0.06f * s, 0.16f * s);
        main.startColor = new ParticleSystem.MinMaxGradient(PortalBright, new Color(0.4f, 0.9f, 1f, 1f));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.gravityModifier = 0.4f;
        main.maxParticles = 400;

        var emission = ps.emission;
        emission.rateOverTime = 0f;
        emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 260) });

        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Hemisphere;
        shape.radius = 0.4f * s;
        shape.rotation = new Vector3(-90f, 0f, 0f);

        var col = ps.colorOverLifetime;
        col.enabled = true;
        var g = new Gradient();
        g.SetKeys(
            new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(CursedPurple, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        col.color = g;
        return ps;
    }
}
