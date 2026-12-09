using UnityEngine;

/// <summary>
/// Background music:
///  - Base music loops during normal gameplay.
///  - When Malevolent Shrine opens, the Sukuna domain track takes over (always starting 2:00 in).
///  - When Unlimited Void opens, the Satoru domain track takes over (from 0:00).
///  - When the domain ends - or its track finishes first - the base music fades back in from where it paused.
/// Domains are detected by their controllers existing (they destroy themselves when the domain ends).
/// </summary>
[DisallowMultipleComponent]
public class GameMusicManager : MonoBehaviour
{
    private enum Track { None, Base, SukunaDomain, SatoruDomain }

    [Header("Clips")]
    public AudioClip baseMusic;
    public AudioClip sukunaDomainMusic;
    public AudioClip satoruDomainMusic;

    [Header("Playback")]
    [Range(0f, 1f)] public float volume = 0.6f;
    [Tooltip("Malevolent Shrine music always starts from this point (seconds).")]
    public float sukunaDomainStartSeconds = 120f;
    public float satoruDomainStartSeconds = 0f;
    [Tooltip("Seconds to fade between tracks.")]
    public float crossfadeSeconds = 0.6f;
    [Tooltip("How often (seconds) to check whether a domain is open.")]
    public float domainCheckInterval = 0.1f;

    private AudioSource _baseSource;
    private AudioSource _domainSource;
    private Track _domainTrack = Track.None;   // domain track currently wanted
    private bool _domainTrackFinished;          // domain song ran out before the domain ended
    private bool _domainTrackStarted;
    private float _nextCheck;

    private void Awake()
    {
        _baseSource = CreateSource("BaseMusic", true);
        _domainSource = CreateSource("DomainMusic", false);
    }

    private AudioSource CreateSource(string name, bool loop)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        AudioSource src = go.AddComponent<AudioSource>();
        src.playOnAwake = false;
        src.loop = loop;
        src.spatialBlend = 0f; // 2D music
        // Music has its own slider: ignore the AudioListener volume, which is the sound-effects slider.
        src.ignoreListenerVolume = true;
        src.volume = 0f;
        src.priority = 0;
        return src;
    }

    private void Start()
    {
        if (baseMusic != null)
        {
            _baseSource.clip = baseMusic;
            _baseSource.time = 0f;
            _baseSource.Play();
        }
    }

    private void Update()
    {
        if (Time.unscaledTime >= _nextCheck)
        {
            _nextCheck = Time.unscaledTime + domainCheckInterval;
            UpdateDomainState();
        }

        // Domain track ended on its own -> hand back to the base music even if the domain is still open.
        // (Only after it has actually started: streamed clips can take a moment to begin.)
        if (_domainTrack != Track.None && !_domainTrackFinished)
        {
            if (_domainSource.isPlaying)
                _domainTrackStarted = true;
            else if (_domainTrackStarted && Application.isFocused)
                _domainTrackFinished = true;
        }

        bool domainPlaying = _domainTrack != Track.None && !_domainTrackFinished;
        float level = volume * GameSettings.MusicVolume; // Settings > Audio > Music
        float step = Time.unscaledDeltaTime / Mathf.Max(0.01f, crossfadeSeconds) * Mathf.Max(0.05f, volume);

        // Domain source fades in/out
        _domainSource.volume = Mathf.MoveTowards(_domainSource.volume, domainPlaying ? level : 0f, step);
        if (!domainPlaying && _domainSource.isPlaying && _domainSource.volume <= 0.001f)
            _domainSource.Stop();

        // Base source: fades out and pauses under a domain, resumes where it left off afterwards
        float baseTarget = domainPlaying ? 0f : level;
        if (!domainPlaying && baseMusic != null && !_baseSource.isPlaying)
        {
            if (_baseSource.time > 0f) _baseSource.UnPause();
            else _baseSource.Play();
        }
        _baseSource.volume = Mathf.MoveTowards(_baseSource.volume, baseTarget, step);
        if (domainPlaying && _baseSource.isPlaying && _baseSource.volume <= 0.001f)
            _baseSource.Pause();
    }

    private void UpdateDomainState()
    {
        Track wanted = Track.None;
        if (FindAnyObjectByType<SukunaDomainExpansionController>() != null)
            wanted = Track.SukunaDomain;
        else if (FindAnyObjectByType<SatoruDomainExpansionController>() != null)
            wanted = Track.SatoruDomain;

        if (wanted == _domainTrack)
            return;

        _domainTrack = wanted;
        _domainTrackFinished = false;
        _domainTrackStarted = false;

        if (wanted == Track.None)
            return; // Update() fades the domain track out and the base music back in

        AudioClip clip = wanted == Track.SukunaDomain ? sukunaDomainMusic : satoruDomainMusic;
        float start = wanted == Track.SukunaDomain ? sukunaDomainStartSeconds : satoruDomainStartSeconds;
        if (clip == null)
        {
            _domainTrackFinished = true; // nothing to play: keep the base music
            return;
        }

        _domainSource.Stop();
        _domainSource.clip = clip;
        _domainSource.volume = 0f;
        _domainSource.time = start < clip.length ? Mathf.Max(0f, start) : 0f;
        _domainSource.Play();
    }
}
