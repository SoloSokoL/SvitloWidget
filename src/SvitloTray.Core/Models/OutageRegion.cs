namespace SvitloTray.Core.Models;

/// <summary>A selectable schedule source (one regional operator).</summary>
public sealed record OutageRegion(string Id, string Name, string? JsonFile)
{
    public const string LvivOfficialId = "lviv";
    public const string BaseUrl = "https://raw.githubusercontent.com/yaroslav2901/OE_OUTAGE_DATA/main/data/";

    /// <summary>All sources; the first one is the official Lvivoblenergo API, the rest are open JSON feeds.</summary>
    public static readonly IReadOnlyList<OutageRegion> All =
    [
        new(LvivOfficialId, "Львівобленерго", null),
        new("cherkasy", "Черкасиобленерго", "Cherkasyoblenergo.json"),
        new("chernihiv", "Чернігівобленерго", "Chernihivoblenergo.json"),
        new("khmelnytskyi", "Хмельницькобленерго", "Khmelnytskoblenerho.json"),
        new("kharkiv", "Харківобленерго", "Kharkivoblenerho.json"),
        new("prykarpattia", "Прикарпаттяобленерго", "Prykarpattiaoblenerho.json"),
        new("poltava", "Полтаваобленерго", "Poltavaoblenergo.json"),
        new("rivne", "Рівнеобленерго", "Rivneoblenergo.json"),
        new("ternopil", "Тернопільобленерго", "Ternopiloblenerho.json"),
        new("zakarpattia", "Закарпаттяобленерго", "Zakarpattiaoblenerho.json"),
        new("zaporizhzhia", "Запоріжжяобленерго", "Zaporizhzhiaoblenergo.json"),
        new("zhytomyr", "Житомиробленерго", "Zhytomyroblenergo.json"),
    ];

    public static OutageRegion Find(string? id) =>
        All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
