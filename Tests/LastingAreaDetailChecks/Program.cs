using System;
using SolastaUnfinishedBusiness.CustomUI;

// Checks for LastingAreaDetail, the texts of a lasting area's detailed hover panel (issue #157): which colour a
// condition's name gets from its type, how a condition's box is listed and written, and the signature that tells
// the panels when to fill again. No game code runs.
// Usage: dotnet run --project Tests/LastingAreaDetailChecks

var count = 0;

void Check(bool value, string name)
{
    if (!value)
    {
        throw new Exception("FAILED: " + name);
    }

    count++;
}

const string Positive = "#00FF00";
const string Negative = "#FF0000";

// --- the tone of a condition, from the game's RuleDefinitions.ConditionType values ---
{
    Check(LastingAreaDetail.ToneOf(0) == LastingAreaConditionTone.Beneficial, "type 0 is beneficial");
    Check(LastingAreaDetail.ToneOf(1) == LastingAreaConditionTone.Neutral, "type 1 is neutral");
    Check(LastingAreaDetail.ToneOf(2) == LastingAreaConditionTone.Detrimental, "type 2 is detrimental");
    Check(LastingAreaDetail.ToneOf(7) == LastingAreaConditionTone.Neutral, "an unknown type counts as neutral");
    Check(LastingAreaDetail.ToneOf(-1) == LastingAreaConditionTone.Neutral, "a negative type counts as neutral");
}

// --- the colour of a condition's name ---
{
    Check(LastingAreaDetail.ColourOf(LastingAreaConditionTone.Beneficial, Positive, Negative) == Positive,
        "a beneficial condition takes the positive colour");
    Check(LastingAreaDetail.ColourOf(LastingAreaConditionTone.Detrimental, Positive, Negative) == Negative,
        "a detrimental condition takes the negative colour");
    Check(LastingAreaDetail.ColourOf(LastingAreaConditionTone.Neutral, Positive, Negative) == null,
        "a neutral condition takes no colour");

    Check(LastingAreaDetail.Coloured("Blinded", Negative) == "<color=#FF0000>Blinded</color>",
        "a coloured name is wrapped in a colour tag");
    Check(LastingAreaDetail.Coloured("Blinded", null) == "Blinded", "no colour leaves the name as it is");
    Check(LastingAreaDetail.Coloured("Blinded", "") == "Blinded", "an empty colour leaves the name as it is");
    Check(LastingAreaDetail.Coloured("", Negative) == "", "an empty name gets no tag");
    Check(LastingAreaDetail.Coloured(null, Negative) == null, "a missing name stays missing");
}

// --- listing the condition boxes ---
{
    var detail = new LastingAreaDetail();

    Check(detail.AddBox("Sickening Radiance", Negative, "  You suffer one level of exhaustion.\r\nThe light ends.\r\n"),
        "a condition with a description gets a box");
    Check(detail.Boxes.Count == 1 &&
          detail.Boxes[0].Name == "Sickening Radiance" &&
          detail.Boxes[0].Colour == Negative &&
          detail.Boxes[0].Description == "You suffer one level of exhaustion.\nThe light ends.",
        "the description is trimmed and its line ends normalized");
    Check(!detail.AddBox("Sickening Radiance", Negative, "You suffer one level of exhaustion.\nThe light ends."),
        "the same condition is listed once");
    Check(!detail.AddBox("Silent", null, null), "no description, no box");
    Check(!detail.AddBox("Silent", null, ""), "an empty description, no box");
    Check(!detail.AddBox("Silent", null, " \r\n "), "a blank description, no box");
    Check(!detail.AddBox(null, null, "Text."), "no name, no box");
    Check(!detail.AddBox("", null, "Text."), "an empty name, no box");
    Check(detail.AddBox("Aura of Protection", Positive, "Adds a bonus to saving throws."),
        "another condition gets its own box");
    Check(detail.AddBox("Sickening Radiance", Negative, "Another text."),
        "the same name with another description is another box");
    Check(detail.Boxes.Count == 3 && detail.Boxes[1].Name == "Aura of Protection",
        "boxes keep the order they were added in");
}

// --- a box's text ---
{
    var harmful = new LastingAreaConditionBox("Sickening Radiance", Negative, "You suffer.");
    var neutral = new LastingAreaConditionBox("Marked", null, "You are marked.");

    Check(LastingAreaDetail.BoxText("{0}: {1}", harmful) ==
          "<b><color=#FF0000>Sickening Radiance</color>:</b> You suffer.",
        "the heading is the coloured name with its colon, in bold, then the description");
    Check(LastingAreaDetail.BoxText("{0}: {1}", neutral) == "<b>Marked:</b> You are marked.",
        "a neutral condition's heading has no colour tag");
    Check(LastingAreaDetail.BoxText("{0} : {1}", neutral) == "<b>Marked :</b> You are marked.",
        "a blank before the colon stays in the heading");
    Check(LastingAreaDetail.BoxText("{0}：{1}", neutral) == "<b>Marked：</b>You are marked.",
        "a pattern without a blank adds none");
    Check(LastingAreaDetail.BoxText("{0}: {1}.", neutral) == "<b>Marked:</b> You are marked..",
        "what follows the description in the pattern is kept");
    Check(LastingAreaDetail.BoxText("{1} ({0})", neutral) == "<b>Marked:</b> You are marked.",
        "a pattern with the description first falls back");
    Check(LastingAreaDetail.BoxText("{0}", neutral) == "<b>Marked:</b> You are marked.",
        "a pattern without a description marker falls back");
    Check(LastingAreaDetail.BoxText(null, neutral) == "<b>Marked:</b> You are marked.",
        "a missing pattern falls back");
    Check(LastingAreaDetail.BoxText("{0}: {1}",
              new LastingAreaConditionBox("Marked", null, "Uses {0} and {1} literally.")) ==
          "<b>Marked:</b> Uses {0} and {1} literally.",
        "markers inside the description are not filled in");
}

// --- the signature ---
{
    LastingAreaDetail Make()
    {
        var detail = new LastingAreaDetail
        {
            CastBy = "Cast by Hero A",
            Affects = "All (harmful)",
            Trigger = "On entering, at start of turn",
            Effect = "DC 17 CON save or take 4d10 radiant damage."
        };

        detail.AddBox("Sickening Radiance", Negative, "You suffer.");

        return detail;
    }

    var same = Make().Signature();

    Check(Make().Signature() == same, "equal texts give equal signatures");

    var other = Make();

    other.CastBy = "Cast by ???";
    Check(other.Signature() != same, "another caster line changes the signature");

    other = Make();
    other.Affects = "All (safe)";
    Check(other.Signature() != same, "another Affects value changes the signature");

    other = Make();
    other.Terrain = "Difficult terrain";
    Check(other.Signature() != same, "a terrain value changes the signature");

    other = Make();
    other.Trigger = null;
    Check(other.Signature() != same, "a missing trigger changes the signature");

    other = Make();
    other.Effect = "DC 15 CON save or take 4d10 radiant damage.";
    Check(other.Signature() != same, "another effect sentence changes the signature");

    other = Make();
    other.Boxes.Clear();
    Check(other.Signature() != same, "a missing box changes the signature");

    other = Make();
    other.Boxes.Clear();
    other.AddBox("Sickening Radiance", Positive, "You suffer.");
    Check(other.Signature() != same, "another box colour changes the signature");

    // a text moved from one field to the next must not look the same
    var first = new LastingAreaDetail { Affects = "a", Terrain = null, Trigger = "b" };
    var second = new LastingAreaDetail { Affects = "a", Terrain = "b", Trigger = null };

    Check(first.Signature() != second.Signature(), "the same text in another field changes the signature");
}

Console.WriteLine($"LastingAreaDetailChecks: {count} checks passed");
