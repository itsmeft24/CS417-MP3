using UnityEngine;

public enum TutorialTopic
{
    CursedEnergyAndHealth = 1,
    CursedSpirits = 2,
    Punch,
    Dismantle,
    Cleave,
    MalevolentShrine,
    Red,
    Blue,
    UnlimitedVoid,
    Defeat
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
            case TutorialTopic.Punch: return "Punch & Collect EXP";
            case TutorialTopic.CursedEnergyAndHealth: return "Cursed Energy & Health";
            case TutorialTopic.CursedSpirits: return "Cursed Spirits";
            case TutorialTopic.MalevolentShrine: return "Domain Expansion: Malevolent Shrine";
            case TutorialTopic.UnlimitedVoid: return "Domain Expansion: Unlimited Void";
            case TutorialTopic.Defeat: return "You Have Fallen";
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
            case TutorialTopic.Defeat:
                return new[]
                {
                    new TutorialPage("Lord Sukuna, you have fallen. Your EXP is gone, and your techniques are sealed. Rise at the crossing and reclaim them with your fists.")
                };

            case TutorialTopic.Punch:
                return new[]
                {
                    new TutorialPage("Lord Sukuna. For now, your fists will suffice. Hold grip, trigger, and a face button together to make a fist."),
                    new TutorialPage("Strike a Ko-Guy with that fist. Walk over its green orb to claim 1 EXP. At 3 EXP, Dismantle will answer your hand.")
                };

            case TutorialTopic.Dismantle:
                return new[]
                {
                    new TutorialPage("Lord Sukuna, at 3 EXP you have regained Dismantle."),
                    new TutorialPage("Hold the right grip and press A or B with your trigger finger off. Flick your right wrist to send a single slash along your cut. It costs 10 cursed energy.")
                };

            case TutorialTopic.Cleave:
                return new[]
                {
                    new TutorialPage("At 7 EXP, Lord Sukuna, Cleave is yours to command."),
                    new TutorialPage("Hold the left grip and press X or Y with your trigger finger off. Flick your left wrist to launch a widening grid of slashes. It costs 10 cursed energy.")
                };

            case TutorialTopic.MalevolentShrine:
                return new[]
                {
                    new TutorialPage("At 15 EXP, Malevolent Shrine is unlocked, Lord Sukuna. It requires a full Combo meter and empties it when cast."),
                    new TutorialPage("Land hits to build Combo, and avoid taking damage or the meter will reset."),
                    new TutorialPage("Hold both grips with your index fingers off the triggers and your thumbs off the buttons and sticks."),
                    new TutorialPage("Face your hands toward one another. Bring the middle knuckles, index fingertips, and thumb tips together. The shrine will rise and rain slashes on either side of you.")
                };

            case TutorialTopic.CursedEnergyAndHealth:
                return new[]
                {
                    new TutorialPage("The upper bar is your cursed energy. Dismantle and Cleave draw from it."),
                    new TutorialPage("Should it run dry, rest a moment. It refills completely in five seconds."),
                    new TutorialPage("The lower bar is your health. It only falls when you are struck. Do not let these insects touch you.")
                };

            case TutorialTopic.CursedSpirits:
                return new[]
                {
                    new TutorialPage("Cursed spirits infest Shibuya Crossing. The masked ones are called Ko-Guys."),
                    new TutorialPage("They fire green cubes. Each hit costs you 5 health, and no more than four will hunt you at once."),
                    new TutorialPage("Exorcise them and collect their green orbs. More will crawl out to replace the fallen.")
                };
        }
        return new TutorialPage[0];
    }

    // ---------------------------------------------------------------- Kusakabe (Satoru Gojo's mentor)

    private static TutorialPage[] KusakabePages(TutorialTopic topic)
    {
        switch (topic)
        {
            case TutorialTopic.Defeat:
                return new[]
                {
                    new TutorialPage("You went down, Gojo. You lost all your EXP and your techniques. You're back at the crossing. Start with your fists and earn them back.")
                };

            case TutorialTopic.Punch:
                return new[]
                {
                    new TutorialPage("Alright, Gojo. Even the strongest needs the basics, so listen up."),
                    new TutorialPage("Hold grip, trigger, and a face button together to make a fist, then punch a Ko-Guy."),
                    new TutorialPage("Walk over the green orb it drops. That's 1 EXP. Get to 3 and you can use Red.")
                };

            case TutorialTopic.Red:
                return new[]
                {
                    new TutorialPage("You hit 3 EXP, Gojo. Red's ready."),
                    new TutorialPage("Hold the left grip, keep your thumb off the face buttons and stick, and flick your left wrist upward. Red pushes spirits away and takes out a Ko-Guy on a direct hit. Costs 15 cursed energy.")
                };

            case TutorialTopic.Blue:
                return new[]
                {
                    new TutorialPage("That's 7 EXP. You've got Blue now, Gojo."),
                    new TutorialPage("Hold the right grip, keep your thumb off the face buttons and stick, and flick your right wrist upward. Blue pulls nearby spirits toward the orb. Costs 10 cursed energy.")
                };

            case TutorialTopic.UnlimitedVoid:
                return new[]
                {
                    new TutorialPage("You hit 15 EXP. Unlimited Void's unlocked, but you need a full Combo meter to cast it. The cast spends the whole meter."),
                    new TutorialPage("Land hits to build Combo. Take a hit yourself and the meter resets."),
                    new TutorialPage("Raise your right hand near eye level with your index finger pointing up. Hold the right grip and rest your thumb on the right stick. Keep your index finger off the trigger."),
                    new TutorialPage("Unlimited Void freezes the spirits it catches. Use the opening.")
                };

            case TutorialTopic.CursedEnergyAndHealth:
                return new[]
                {
                    new TutorialPage("Top bar's your cursed energy. Red and Blue burn through it."),
                    new TutorialPage("Run out? Take a breather. It's full again in five seconds."),
                    new TutorialPage("Bottom bar's your health. It only drops when you get hit, so don't get hit.")
                };

            case TutorialTopic.CursedSpirits:
                return new[]
                {
                    new TutorialPage("Those things in the crossing are cursed spirits. The masked ones are Ko-Guys."),
                    new TutorialPage("They shoot green cubes. Five damage each, and up to four of them at once."),
                    new TutorialPage("Take them out and grab the green orbs. More will keep showing up, so stay sharp.")
                };
        }
        return new TutorialPage[0];
    }
}
