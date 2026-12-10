using UnityEngine;

/// <summary>
/// Holds references to the mentor portrait sprites in Assets/UI/Portraits/ so they load reliably
/// in both Editor Play Mode and standalone builds via Resources.Load("MentorPortraitSet").
/// </summary>
public class MentorPortraitSet : ScriptableObject
{
    [Header("Uraume")]
    public Sprite uraumeNeutral;
    public Sprite uraumeConcerned;
    public Sprite uraumeIrritated;

    [Header("Kusakabe")]
    public Sprite kusakabeNeutral;
    public Sprite kusakabeConcerned;
    public Sprite kusakabeIrritated;

    private static MentorPortraitSet _cached;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCache() => _cached = null;

    public static MentorPortraitSet Load()
    {
        if (_cached == null)
            _cached = Resources.Load<MentorPortraitSet>("MentorPortraitSet");
        return _cached;
    }

    public Sprite GetSprite(string mentorName, MentorExpression expression)
    {
        bool isKusakabe = !string.IsNullOrEmpty(mentorName) &&
                          mentorName.IndexOf("Kusakabe", System.StringComparison.OrdinalIgnoreCase) >= 0;

        if (isKusakabe)
        {
            switch (expression)
            {
                case MentorExpression.Concerned: return kusakabeConcerned != null ? kusakabeConcerned : kusakabeNeutral;
                case MentorExpression.Irritated: return kusakabeIrritated != null ? kusakabeIrritated : kusakabeNeutral;
                default: return kusakabeNeutral;
            }
        }

        switch (expression)
        {
            case MentorExpression.Concerned: return uraumeConcerned != null ? uraumeConcerned : uraumeNeutral;
            case MentorExpression.Irritated: return uraumeIrritated != null ? uraumeIrritated : uraumeNeutral;
            default: return uraumeNeutral;
        }
    }
}
