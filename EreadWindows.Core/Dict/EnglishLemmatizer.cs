namespace EreadWindows.Core.Dict;

/// <summary>
/// Lightweight offline English lemmatizer for dictionary fallback lookups
/// (similar to GoldenDict's morphology rules).
/// </summary>
public static class EnglishLemmatizer
{
    private static readonly Dictionary<string, string> Irregulars = new(StringComparer.Ordinal)
    {
        // Irregular verbs
        ["was"] = "be", ["were"] = "be", ["been"] = "be", ["being"] = "be", ["am"] = "be", ["is"] = "be", ["are"] = "be",
        ["had"] = "have", ["has"] = "have", ["having"] = "have",
        ["did"] = "do", ["does"] = "do", ["done"] = "do",
        ["went"] = "go", ["gone"] = "go", ["goes"] = "go",
        ["said"] = "say", ["made"] = "make", ["came"] = "come", ["saw"] = "see", ["seen"] = "see",
        ["knew"] = "know", ["known"] = "know", ["got"] = "get", ["gotten"] = "get",
        ["gave"] = "give", ["given"] = "give", ["found"] = "find", ["thought"] = "think",
        ["told"] = "tell", ["became"] = "become", ["left"] = "leave", ["felt"] = "feel",
        ["brought"] = "bring", ["began"] = "begin", ["begun"] = "begin", ["kept"] = "keep",
        ["held"] = "hold", ["wrote"] = "write", ["written"] = "write", ["stood"] = "stand",
        ["heard"] = "hear", ["meant"] = "mean", ["met"] = "meet", ["ran"] = "run",
        ["paid"] = "pay", ["sat"] = "sit", ["spoke"] = "speak", ["spoken"] = "speak",
        ["led"] = "lead", ["grew"] = "grow", ["grown"] = "grow", ["lost"] = "lose",
        ["fell"] = "fall", ["fallen"] = "fall", ["sent"] = "send", ["built"] = "build",
        ["understood"] = "understand", ["drew"] = "draw", ["drawn"] = "draw",
        ["broke"] = "break", ["broken"] = "break", ["spent"] = "spend", ["rose"] = "rise", ["risen"] = "rise",
        ["drove"] = "drive", ["driven"] = "drive", ["bought"] = "buy", ["wore"] = "wear", ["worn"] = "wear",
        ["chose"] = "choose", ["chosen"] = "choose", ["ate"] = "eat", ["eaten"] = "eat",
        ["drank"] = "drink", ["drunk"] = "drink", ["sang"] = "sing", ["sung"] = "sing",
        ["swam"] = "swim", ["swum"] = "swim", ["flew"] = "fly", ["flown"] = "fly",
        ["threw"] = "throw", ["thrown"] = "throw", ["caught"] = "catch", ["taught"] = "teach",
        ["fought"] = "fight", ["sought"] = "seek", ["sold"] = "sell", ["slept"] = "sleep",
        ["swept"] = "sweep", ["wept"] = "weep", ["crept"] = "creep", ["fed"] = "feed",
        ["fled"] = "flee", ["forgave"] = "forgive", ["forgiven"] = "forgive",
        ["forgot"] = "forget", ["forgotten"] = "forget", ["froze"] = "freeze", ["frozen"] = "freeze",
        ["hid"] = "hide", ["hidden"] = "hide", ["rode"] = "ride", ["ridden"] = "ride",
        ["shook"] = "shake", ["shaken"] = "shake", ["stole"] = "steal", ["stolen"] = "steal",
        ["struck"] = "strike", ["swore"] = "swear", ["sworn"] = "swear",
        ["tore"] = "tear", ["torn"] = "tear", ["woke"] = "wake", ["woken"] = "wake",
        ["won"] = "win", ["wound"] = "wind", ["bound"] = "bind", ["dealt"] = "deal",
        ["dug"] = "dig", ["hung"] = "hang", ["laid"] = "lay", ["lain"] = "lie", ["lit"] = "light",
        ["proved"] = "prove", ["proven"] = "prove", ["sank"] = "sink", ["sunk"] = "sink",
        ["shot"] = "shoot", ["shrank"] = "shrink", ["shrunk"] = "shrink", ["slid"] = "slide",
        ["spun"] = "spin", ["sprang"] = "spring", ["sprung"] = "spring", ["stuck"] = "stick",
        ["stung"] = "sting", ["swung"] = "swing", ["took"] = "take", ["taken"] = "take",
        // Irregular plurals & comparatives
        ["children"] = "child", ["men"] = "man", ["women"] = "woman", ["people"] = "person",
        ["feet"] = "foot", ["teeth"] = "tooth", ["geese"] = "goose", ["mice"] = "mouse",
        ["oxen"] = "ox", ["criteria"] = "criterion", ["phenomena"] = "phenomenon",
        ["analyses"] = "analysis", ["bases"] = "basis", ["crises"] = "crisis",
        ["hypotheses"] = "hypothesis", ["theses"] = "thesis", ["indices"] = "index",
        ["matrices"] = "matrix", ["vertices"] = "vertex", ["appendices"] = "appendix",
        ["better"] = "good", ["best"] = "good", ["worse"] = "bad", ["worst"] = "bad",
        ["further"] = "far", ["furthest"] = "far", ["farther"] = "far", ["farthest"] = "far"
    };

    /// <summary>
    /// Generates ordered lemma candidates for <paramref name="word"/> (excluding <paramref name="word"/> itself).
    /// </summary>
    public static List<string> GenerateCandidates(string word)
    {
        string raw = word.Trim();
        if (raw.Length < 3)
        {
            return new List<string>();
        }

        string lower = raw.ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();

        void Add(string candidate)
        {
            if (candidate.Length >= 2 &&
                !string.Equals(candidate, lower, StringComparison.Ordinal) &&
                !string.Equals(candidate, raw, StringComparison.Ordinal) &&
                seen.Add(candidate))
            {
                ordered.Add(candidate);
            }
        }

        // Possessive 's / ’s
        if (lower.EndsWith("'s", StringComparison.Ordinal) || lower.EndsWith("\u2019s", StringComparison.Ordinal))
        {
            string baseWord = lower[..^2];
            if (baseWord.Length >= 2) Add(baseWord);
        }

        // Irregular lookup
        if (Irregulars.TryGetValue(lower, out var irregular))
        {
            Add(irregular);
        }

        // Plurals & 3rd-person singular
        if (lower.EndsWith("ies", StringComparison.Ordinal) && lower.Length > 4)
        {
            Add(lower[..^3] + "y");
        }
        if (lower.EndsWith("ves", StringComparison.Ordinal) && lower.Length > 4)
        {
            Add(lower[..^3] + "f");
            Add(lower[..^3] + "fe");
        }
        if (lower.EndsWith("es", StringComparison.Ordinal) && lower.Length > 3)
        {
            Add(lower[..^2]);
            Add(lower[..^1]);
        }
        if (lower.EndsWith("s", StringComparison.Ordinal) &&
            !lower.EndsWith("ss", StringComparison.Ordinal) &&
            !lower.EndsWith("us", StringComparison.Ordinal) &&
            !lower.EndsWith("is", StringComparison.Ordinal))
        {
            Add(lower[..^1]);
        }

        // Past tense / past participle (-ed)
        if (lower.EndsWith("ied", StringComparison.Ordinal) && lower.Length > 4)
        {
            Add(lower[..^3] + "y");
        }
        if (lower.EndsWith("ed", StringComparison.Ordinal) && lower.Length > 4)
        {
            string stem = lower[..^2];
            Add(stem);
            Add(stem + "e");
            if (stem.Length >= 3 && stem[^1] == stem[^2])
            {
                Add(stem[..^1]);
            }
        }

        // Present participle / gerund (-ing)
        if (lower.EndsWith("ying", StringComparison.Ordinal) && lower.Length > 5)
        {
            Add(lower[..^4] + "ie");
        }
        if (lower.EndsWith("ing", StringComparison.Ordinal) && lower.Length > 5)
        {
            string stem = lower[..^3];
            Add(stem);
            Add(stem + "e");
            if (stem.Length >= 3 && stem[^1] == stem[^2])
            {
                Add(stem[..^1]);
            }
        }

        // Comparatives & superlatives (-er, -est)
        if (lower.EndsWith("ier", StringComparison.Ordinal) && lower.Length > 4)
        {
            Add(lower[..^3] + "y");
        }
        if (lower.EndsWith("er", StringComparison.Ordinal) && lower.Length > 4)
        {
            string stem = lower[..^2];
            Add(stem);
            Add(stem + "e");
            if (stem.Length >= 3 && stem[^1] == stem[^2])
            {
                Add(stem[..^1]);
            }
        }
        if (lower.EndsWith("iest", StringComparison.Ordinal) && lower.Length > 5)
        {
            Add(lower[..^4] + "y");
        }
        if (lower.EndsWith("est", StringComparison.Ordinal) && lower.Length > 5)
        {
            string stem = lower[..^3];
            Add(stem);
            Add(stem + "e");
            if (stem.Length >= 3 && stem[^1] == stem[^2])
            {
                Add(stem[..^1]);
            }
        }

        // Adverbs (-ly)
        if (lower.EndsWith("ily", StringComparison.Ordinal) && lower.Length > 5)
        {
            Add(lower[..^3] + "y");
        }
        else if (lower.EndsWith("ly", StringComparison.Ordinal) && lower.Length > 5)
        {
            Add(lower[..^2]);
            Add(lower[..^2] + "e");
        }

        return ordered;
    }
}

