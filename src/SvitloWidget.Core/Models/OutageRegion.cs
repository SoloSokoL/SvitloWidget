namespace SvitloWidget.Core.Models;

/// <summary>A selectable schedule source (one regional operator).</summary>
/// <param name="Url">Full URL of the JSON feed; null for the official Lvivoblenergo API.</param>
/// <param name="Groups">Queue/group names offered for this source.</param>
public sealed record OutageRegion(string Id, string Name, string? Url, IReadOnlyList<string> Groups, string? DirectUrl = null)
{
    private const string YasnoBase = "https://app.yasno.ua/api/blackout-service/public/shutdowns/regions/";
    public const string LvivOfficialId = "lviv";
    private const string OeBase = "https://raw.githubusercontent.com/yaroslav2901/OE_OUTAGE_DATA/main/data/";
    private const string DtekBase = "https://raw.githubusercontent.com/uapowerguardkit/outage-data-ua/main/data/";

    /// <summary>Standard 12 sub-queues: 1.1, 1.2 ... 6.2.</summary>
    public static readonly IReadOnlyList<string> StandardGroups = Enumerable.Range(1, 6)
        .SelectMany(n => new[] { $"{n}.1", $"{n}.2" }).ToList();

    private static IReadOnlyList<string> FirstSubQueues(int count) =>
        Enumerable.Range(1, count).Select(n => $"{n}.1").ToList();

    /// <summary>All sources; the first one is the official Lvivoblenergo API, the rest are open JSON feeds.</summary>
    public static readonly IReadOnlyList<OutageRegion> All =
    [
        new(LvivOfficialId, "Львівобленерго", null, StandardGroups),
        new("kyiv", "ДТЕК • Київ", DtekBase + "kyiv.json", FirstSubQueues(60), YasnoBase + "25/dsos/902/planned-outages"),
        new("kyiv-region", "ДТЕК • Київська область", DtekBase + "kyiv-region.json", StandardGroups),
        new("odesa", "ДТЕК • Одеса", DtekBase + "odesa.json", StandardGroups),
        new("dnipro", "ДТЕК • Дніпро", DtekBase + "dnipro.json", FirstSubQueues(18), YasnoBase + "3/dsos/301/planned-outages"),
        new("dnipro-cek", "Дніпро ЦЕК", "https://raw.githubusercontent.com/szheliab/DNIPRO_CEK_PARSER/main/out/cek.json", StandardGroups, YasnoBase + "3/dsos/303/planned-outages"),
        new("vinnytsia", "Вінницяобленерго", "https://raw.githubusercontent.com/vn-progr/gpv-voe-vinnytsia/main/data/Vinnytsiaoblenerho.json", StandardGroups),
        new("cherkasy", "Черкасиобленерго", OeBase + "Cherkasyoblenergo.json", StandardGroups),
        new("chernihiv", "Чернігівобленерго", OeBase + "Chernihivoblenergo.json", StandardGroups),
        new("khmelnytskyi", "Хмельницькобленерго", OeBase + "Khmelnytskoblenerho.json", StandardGroups),
        new("kharkiv", "Харківобленерго", OeBase + "Kharkivoblenerho.json", StandardGroups),
        new("prykarpattia", "Прикарпаттяобленерго", OeBase + "Prykarpattiaoblenerho.json", StandardGroups, "https://be-svitlo.oe.if.ua/schedule-by-queue?queue={group}"),
        new("poltava", "Полтаваобленерго", OeBase + "Poltavaoblenergo.json", StandardGroups),
        new("rivne", "Рівнеобленерго", OeBase + "Rivneoblenergo.json", StandardGroups),
        new("ternopil", "Тернопільобленерго", OeBase + "Ternopiloblenerho.json", StandardGroups),
        new("zakarpattia", "Закарпаттяобленерго", OeBase + "Zakarpattiaoblenerho.json", StandardGroups),
        new("zaporizhzhia", "Запоріжжяобленерго", OeBase + "Zaporizhzhiaoblenergo.json", StandardGroups),
        new("zhytomyr", "Житомиробленерго", OeBase + "Zhytomyroblenergo.json", StandardGroups),
        new("sumy", "Сумиобленерго", DtekBase + "sumy.json", StandardGroups),
        new("mykolaiv", "Миколаївобленерго", DtekBase + "mykolaiv.json", StandardGroups),
        new("kirovohrad", "Кіровоградобленерго", DtekBase + "kirovohrad.json", StandardGroups),
        new("volyn", "Волиньобленерго", DtekBase + "volyn.json", StandardGroups),
    ];

    public static OutageRegion Find(string? id) =>
        All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>Returns <paramref name="group"/> if this source has it, otherwise the first group.</summary>
    public string NormalizeGroup(string? group) =>
        Groups.FirstOrDefault(g => string.Equals(g, group, StringComparison.OrdinalIgnoreCase)) ?? Groups[0];
}
