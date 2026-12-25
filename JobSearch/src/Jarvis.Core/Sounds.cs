using System.Text;

namespace Jarvis.Core;

/// <summary>Words that sound the same. When I say gym, the microphone writes "Jim".</summary>
public static class Sounds
{
    /// <summary>The one of my words that sounds like what was heard, unless that is one of my words already.</summary>
    public static string? Like(string heard, IReadOnlyCollection<string> mine)
    {
        if (mine.Contains(heard, StringComparer.OrdinalIgnoreCase)) return null;
        var key = Key(heard);
        return key.Length < 3 ? null : mine.FirstOrDefault(w => Key(w) == key);
    }

    /// <summary>Roughly how a word sounds in English and Swedish: "gym", "Jim" and "jäm" are all "jEm".</summary>
    static string Key(string word)
    {
        var w = word.ToLowerInvariant();
        var key = new StringBuilder();
        for (var i = 0; i < w.Length; i++)
        {
            var next = i + 1 < w.Length ? w[i + 1] : ' ';
            var sound = w[i] switch
            {
                'e' or 'i' or 'y' or 'ä' or 'ö' or 'é' => 'E',
                'a' or 'o' or 'u' or 'å' => 'A',
                'g' when "eiyäö".Contains(next) => 'j',
                'c' when "eiy".Contains(next) => 's',
                'c' or 'q' => 'k',
                'p' when next == 'h' => 'f',
                'h' when i > 0 => ' ',
                'w' => 'v',
                'z' => 's',
                var c => c,
            };
            if (sound != ' ' && (key.Length == 0 || key[^1] != sound)) key.Append(sound);
        }
        return key.ToString();
    }
}
