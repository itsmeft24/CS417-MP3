using UnityEngine;

public enum TutorialTopic
{
    HandSigns = 0,
    CursedEnergyAndHealth = 1,
    CursedSpirits = 2
}

/// <summary>Something the player must do before a page finishes (instead of the auto-advance timer).</summary>
public enum TutorialObjective
{
    None,
    PerformDismantle
}

public struct TutorialPage
{
    public string Text;
    public TutorialObjective Objective;

    public TutorialPage(string text, TutorialObjective objective = TutorialObjective.None)
    {
        Text = text;
        Objective = objective;
    }
}

public struct MentorInfo
{
    public string Name;
    /// <summary>Letter(s) drawn on the placeholder portrait.</summary>
    public string Initials;
    public Color Color;
    /// <summary>Optional portrait: put a Sprite at Assets/Resources/Mentors/&lt;PortraitResource&gt; to replace the placeholder.</summary>
    public string PortraitResource;
}

/// <summary>
/// All mentor names and tutorial dialogue in one place.
/// ===========================================================================================
///  PLACEHOLDER LINES - replace the strings below with the final mentor dialogue.
///  Each string is one popup page; add or remove pages freely.
/// ===========================================================================================
/// </summary>
public static class TutorialContent
{
    public static MentorInfo MentorFor(PlayableCharacter vessel)
    {
        if (vessel == PlayableCharacter.Gojo)
        {
            return new MentorInfo
            {
                Name = "Kusakabe",
                Initials = "K",
                Color = new Color(0.78f, 0.64f, 0.39f, 1f), // muted gold
                PortraitResource = "Mentors/Kusakabe"
            };
        }

        return new MentorInfo
        {
            Name = "Uraume",
            Initials = "U",
            Color = new Color(0.62f, 0.86f, 1f, 1f), // ice blue
            PortraitResource = "Mentors/Uraume"
        };
    }

    public static string TopicTitle(TutorialTopic topic)
    {
        switch (topic)
        {
            case TutorialTopic.HandSigns: return "Hand Signs & Techniques";
            case TutorialTopic.CursedEnergyAndHealth: return "Cursed Energy & Health";
            case TutorialTopic.CursedSpirits: return "Cursed Spirits";
            default: return topic.ToString();
        }
    }

    public static TutorialPage[] Pages(PlayableCharacter vessel, TutorialTopic topic)
    {
        return vessel == PlayableCharacter.Gojo ? KusakabePages(topic) : UraumePages(topic);
    }

    // ---------------------------------------------------------------- Uraume (Ryomen Sukuna's mentor)

    private static TutorialPage[] UraumePages(TutorialTopic topic)
    {
        switch (topic)
        {
            case TutorialTopic.HandSigns:
                return new[]
                {
                    new TutorialPage("Lord Sukuna. Allow me to remind you how your technique answers your hands."),
                    new TutorialPage("Hold the grip and press A or B (X or Y on the left hand), keeping your trigger finger off. That is the sign for Dismantle."),
                    new TutorialPage("Now flick your wrist. The slash flies the way you cut, and each one costs 5 cursed energy. Try it now.",
                        TutorialObjective.PerformDismantle),
                    new TutorialPage("Flawless, as always.")
                };

            case TutorialTopic.CursedEnergyAndHealth:
                return new[]
                {
                    new TutorialPage("The upper bar is your cursed energy. Every technique draws from it."),
                    new TutorialPage("Should it run dry, rest a moment. It refills completely in five seconds."),
                    new TutorialPage("The lower bar is your health. It only falls when you are struck. Do not let these insects touch you.")
                };

            case TutorialTopic.CursedSpirits:
                return new[]
                {
                    new TutorialPage("Cursed spirits infest Shibuya Crossing. The masked ones are called Ko-Guys."),
                    new TutorialPage("They fire green cubes. Each hit costs you 5 health, and no more than four will hunt you at once."),
                    new TutorialPage("Cut them down with Dismantle. More will crawl out to replace the fallen.")
                };
        }
        return new TutorialPage[0];
    }

    // ---------------------------------------------------------------- Kusakabe (Satoru Gojo's mentor)

    private static TutorialPage[] KusakabePages(TutorialTopic topic)
    {
        switch (topic)
        {
            case TutorialTopic.HandSigns:
                return new[]
                {
                    new TutorialPage("Alright, Gojo. Even the strongest needs the basics, so listen up."),
                    new TutorialPage("Hold grip and press A or B (X or Y on the left hand), trigger finger off. That's your hand sign."),
                    new TutorialPage("Now flick your wrist to throw the slash. Costs 5 cursed energy a pop. Go on, try it.",
                        TutorialObjective.PerformDismantle),
                    new TutorialPage("Not bad. Don't let it go to your head.")
                };

            case TutorialTopic.CursedEnergyAndHealth:
                return new[]
                {
                    new TutorialPage("Top bar's your cursed energy. Techniques burn through it."),
                    new TutorialPage("Run out? Take a breather. It's full again in five seconds."),
                    new TutorialPage("Bottom bar's your health. It only drops when you get hit, so don't get hit.")
                };

            case TutorialTopic.CursedSpirits:
                return new[]
                {
                    new TutorialPage("Those things in the crossing are cursed spirits. The masked ones are Ko-Guys."),
                    new TutorialPage("They shoot green cubes. Five damage each, and up to four of them at once."),
                    new TutorialPage("Take them out with your technique. More will keep showing up, so stay sharp.")
                };
        }
        return new TutorialPage[0];
    }
}
