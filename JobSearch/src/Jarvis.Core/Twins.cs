namespace Jarvis.Core;

/// <summary>Words for the same thing in English and Swedish, so "flyg" finds "Flight" and "when do I work?" finds "Jobb".</summary>
public static class Twins
{
    static readonly Dictionary<string, int> Groups = new[]
    {
        "flight flights fly flying plane land landing flyg flyget flygen flyger flyga landar", "train trains tåg tåget", "bus buses buss bussen", "trip travel travelling resa resan reser åker",
        "dentist tandläkare tandläkaren tandläkartid", "doctor läkare läkaren läkartid doktor doktorn vårdcentral vårdcentralen", "haircut hairdresser barber klippning klippa frisör frisören",
        "work working job shift jobb jobbet jobba jobbar arbete arbetar arbetspass", "meeting meetings meet möte mötet möten", "interview interviews intervju intervjun", "lecture lectures föreläsning föreläsningen föreläsningar",
        "class classes lesson lektion lektionen lektioner", "lab labs labb labben laboration", "gym workout training träning träningen träna tränar", "match game matchen",
        "breakfast frukost frukosten", "lunch lunchen", "dinner middag middagen", "party fest festen kalas kalaset", "birthday födelsedag födelsedagen", "wedding bröllop bröllopet", "movie film filmen bio cinema",
        "hifz hifdh memorizing memorising", "laundry tvätt tvätta tvättid tvättstuga tvättstugan", "cleaning städning städa",
    }.SelectMany((group, i) => group.Split(' ').Select(w => (w, i))).ToDictionary(x => x.w, x => x.i);

    public static IEnumerable<string> Words => Groups.Keys;
    public static bool Known(string word) => Groups.ContainsKey(word);
    public static bool Same(string a, string b) => Groups.TryGetValue(a, out var x) && Groups.TryGetValue(b, out var y) && x == y;
}
