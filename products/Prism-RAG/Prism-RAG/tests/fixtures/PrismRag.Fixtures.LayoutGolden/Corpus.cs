namespace PrismRag.Fixtures.LayoutGolden;

/// <summary>Text for the generated pages, written for the generated page set of WP-0.9. Three languages, as the work package asks.</summary>
internal static class Corpus
{
    public static readonly string[] Languages = ["en", "de", "zh"];

    public static string[] Sentences(string language) => language switch
    {
        "en" => _english,
        "de" => _german,
        "zh" => _chinese,
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string[] Headings(string language) => language switch
    {
        "en" => ["Background and scope", "Methods of measurement", "Results for the year", "Maintenance of the network", "Costs and funding", "Outlook", "Findings of the survey", "Summary of the review"],
        "de" => ["Hintergrund und Umfang", "Verfahren der Messung", "Ergebnisse des Jahres", "Instandhaltung des Netzes", "Kosten und Finanzierung", "Ausblick", "Ergebnisse der Umfrage", "Zusammenfassung der Prüfung"],
        "zh" => ["背景与范围", "测量方法", "年度结果", "管网维护", "费用与资金", "未来展望", "调查结论", "审查摘要"],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string[] Titles(string language) => language switch
    {
        "en" => ["Annual Report of the Regional Water Board", "The State of the City Libraries", "Railway Timetable Review", "A Survey of Rural Bus Services"],
        "de" => ["Jahresbericht des regionalen Wasserverbands", "Zur Lage der städtischen Bibliotheken", "Überprüfung des Bahnfahrplans", "Eine Erhebung der ländlichen Buslinien"],
        "zh" => ["区域水务局年度报告", "城市图书馆现状", "铁路时刻表评估", "乡村公交服务调查"],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string[] RunningHeads(string language) => language switch
    {
        "en" => ["Regional Water Board — Annual Report", "City Libraries — Review", "Transport Survey — Working Paper"],
        "de" => ["Regionaler Wasserverband — Jahresbericht", "Städtische Bibliotheken — Bericht", "Verkehrserhebung — Arbeitspapier"],
        "zh" => ["区域水务局 — 年度报告", "城市图书馆 — 评估报告", "交通调查 — 工作文件"],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string PageWord(string language) => language switch { "en" => "Page", "de" => "Seite", _ => "第" };

    public static string PageLabel(string language, int number) => language == "zh" ? $"第 {number} 页" : $"{PageWord(language)} {number}";

    public static string FigureLabel(string language, int number) => language switch { "en" => $"Figure {number}:", "de" => $"Abbildung {number}:", _ => $"图 {number}：" };

    public static string TableLabel(string language, int number) => language switch { "en" => $"Table {number}:", "de" => $"Tabelle {number}:", _ => $"表 {number}：" };

    public static string[] ListItems(string language) => language switch
    {
        "en" =>
        [
            "Replace the oldest pumps before the winter season begins.",
            "Publish the measurements of every station each month.",
            "Train two more technicians for the northern district.",
            "Review the contracts with the three largest suppliers.",
            "Open the reading rooms on Sunday afternoons.",
            "Repair the roof of the depot at the harbour.",
        ],
        "de" =>
        [
            "Die ältesten Pumpen vor Beginn des Winters ersetzen.",
            "Die Messwerte jeder Station monatlich veröffentlichen.",
            "Zwei weitere Techniker für den nördlichen Bezirk ausbilden.",
            "Die Verträge mit den drei größten Lieferanten prüfen.",
            "Die Lesesäle am Sonntagnachmittag öffnen.",
            "Das Dach des Depots am Hafen ausbessern.",
        ],
        "zh" =>
        [
            "在冬季到来之前更换最旧的水泵。",
            "每月公布各个监测站的测量数据。",
            "为北部地区再培训两名技术人员。",
            "审查与三家最大供应商签订的合同。",
            "在星期日下午开放阅览室。",
            "修缮港口仓库的屋顶。",
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string[] ColumnNames(string language) => language switch
    {
        "en" => ["District", "Stations", "Volume", "Cost", "Staff", "Change", "Visitors", "Rating"],
        "de" => ["Bezirk", "Stationen", "Menge", "Kosten", "Personal", "Änderung", "Besucher", "Bewertung"],
        "zh" => ["地区", "站点", "水量", "费用", "人员", "变化", "访客", "评级"],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string[] RowNames(string language) => language switch
    {
        "en" => ["North", "South", "East", "West", "Harbour", "Old Town", "Riverside", "Uplands", "Central", "Lakeside"],
        "de" => ["Nord", "Süd", "Ost", "West", "Hafen", "Altstadt", "Flussufer", "Hochland", "Mitte", "Seeufer"],
        "zh" => ["北区", "南区", "东区", "西区", "港口", "老城", "河岸", "高地", "中心", "湖畔"],
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    public static string GroupName(string language, int index) => language switch
    {
        "en" => index == 0 ? "First half" : "Second half",
        "de" => index == 0 ? "Erstes Halbjahr" : "Zweites Halbjahr",
        _ => index == 0 ? "上半年" : "下半年",
    };

    private static readonly string[] _english =
    [
        "The board supplies drinking water to forty-two towns and villages in the valley.",
        "Every station was inspected twice during the year, once in spring and once in autumn.",
        "Demand rose by three per cent, mostly because of the dry summer.",
        "The oldest pipes in the network were laid more than ninety years ago.",
        "Leaks are found by listening to the pipes at night, when the streets are quiet.",
        "A new reservoir above the eastern ridge will be finished in two years.",
        "The laboratory tested eleven thousand samples and found no serious fault.",
        "Households paid slightly less than in the year before, while farms paid more.",
        "Most complaints concerned the taste of the water after heavy rain.",
        "The pumping station at the harbour was closed for six weeks for repairs.",
        "Staff numbers stayed the same, although four engineers retired.",
        "The library lent more books to children than in any earlier year.",
        "Opening hours were extended on weekdays and reduced on Saturdays.",
        "Readers asked for more quiet rooms and for better light at the desks.",
        "The reading room on the second floor was repainted and given new shelves.",
        "Trains on the northern line ran on time on nine days out of ten.",
        "The timetable was changed in June so that buses meet the evening trains.",
        "Passengers in the villages wait longer than those who live in the town.",
        "A single ticket now covers the bus, the tram and the ferry.",
        "The survey reached about two thousand people in sixteen villages.",
        "Many of those who answered said that the last bus leaves too early.",
        "The council will decide next spring whether the service is extended.",
        "Costs were kept below the budget by delaying work on the depot.",
        "The figures in this chapter were checked against the records of each district.",
        "Further detail is given in the tables at the end of the report.",
        "No change is proposed to the rules that govern the use of the archive.",
        "The committee met eight times and published the minutes of every meeting.",
        "Rainfall in the hills was the lowest since records began.",
        "Two bridges were strengthened so that heavier vehicles can cross them.",
        "The new meters send their readings by radio once every hour.",
    ];

    private static readonly string[] _german =
    [
        "Der Verband versorgt zweiundvierzig Städte und Dörfer im Tal mit Trinkwasser.",
        "Jede Station wurde im Laufe des Jahres zweimal geprüft, im Frühjahr und im Herbst.",
        "Der Verbrauch stieg um drei Prozent, vor allem wegen des trockenen Sommers.",
        "Die ältesten Rohre des Netzes wurden vor über neunzig Jahren verlegt.",
        "Undichte Stellen findet man, indem man nachts an den Rohren horcht.",
        "Ein neuer Speicher oberhalb des östlichen Höhenzugs wird in zwei Jahren fertig.",
        "Das Labor untersuchte elftausend Proben und fand keinen schweren Mangel.",
        "Haushalte zahlten etwas weniger als im Vorjahr, Höfe dagegen mehr.",
        "Die meisten Beschwerden betrafen den Geschmack des Wassers nach starkem Regen.",
        "Das Pumpwerk am Hafen blieb wegen Reparaturen sechs Wochen geschlossen.",
        "Die Zahl der Beschäftigten blieb gleich, obwohl vier Ingenieure in den Ruhestand gingen.",
        "Die Bibliothek verlieh mehr Bücher an Kinder als in jedem früheren Jahr.",
        "Die Öffnungszeiten wurden werktags verlängert und samstags gekürzt.",
        "Die Leser wünschten sich mehr ruhige Räume und besseres Licht an den Tischen.",
        "Der Lesesaal im zweiten Stock wurde gestrichen und erhielt neue Regale.",
        "Die Züge der nördlichen Strecke fuhren an neun von zehn Tagen pünktlich.",
        "Der Fahrplan wurde im Juni geändert, damit die Busse die Abendzüge erreichen.",
        "Fahrgäste in den Dörfern warten länger als jene, die in der Stadt wohnen.",
        "Ein einziger Fahrschein gilt nun für Bus, Straßenbahn und Fähre.",
        "Die Umfrage erreichte etwa zweitausend Menschen in sechzehn Dörfern.",
        "Viele der Befragten sagten, der letzte Bus fahre zu früh ab.",
        "Der Rat entscheidet im nächsten Frühjahr, ob das Angebot erweitert wird.",
        "Die Kosten blieben unter dem Budget, weil Arbeiten am Depot verschoben wurden.",
        "Die Zahlen dieses Kapitels wurden mit den Unterlagen jedes Bezirks abgeglichen.",
        "Weitere Einzelheiten stehen in den Tabellen am Ende des Berichts.",
        "An den Regeln für die Nutzung des Archivs soll sich nichts ändern.",
        "Der Ausschuss tagte achtmal und veröffentlichte die Protokolle jeder Sitzung.",
        "In den Hügeln fiel so wenig Regen wie noch nie seit Beginn der Aufzeichnungen.",
        "Zwei Brücken wurden verstärkt, damit schwerere Fahrzeuge sie überqueren können.",
        "Die neuen Zähler übermitteln ihre Werte stündlich per Funk.",
    ];

    private static readonly string[] _chinese =
    [
        "水务局为山谷中的四十二个城镇和村庄供应饮用水。",
        "每个监测站在一年中接受两次检查，一次在春季，一次在秋季。",
        "由于夏季干旱，用水需求增长了百分之三。",
        "管网中最旧的管道是九十多年前铺设的。",
        "技术人员在夜间街道安静时通过听音查找漏水点。",
        "东部山脊上方的新水库将在两年内建成。",
        "实验室检测了一万一千份样品，没有发现严重问题。",
        "居民用户的费用比上一年略有下降，而农场的费用有所上升。",
        "大多数投诉与大雨之后水的味道有关。",
        "港口泵站因维修关闭了六个星期。",
        "虽然有四名工程师退休，员工总数保持不变。",
        "图书馆借给儿童的图书比以往任何一年都多。",
        "工作日的开放时间延长，星期六的开放时间缩短。",
        "读者希望有更多安静的房间和更好的桌面照明。",
        "二楼的阅览室重新粉刷并安装了新书架。",
        "北线列车十天中有九天准点运行。",
        "时刻表在六月进行了调整，使公交车能够衔接晚间列车。",
        "村庄里的乘客比住在城里的乘客等待的时间更长。",
        "现在一张车票可以同时乘坐公交车、电车和渡轮。",
        "这次调查覆盖了十六个村庄的大约两千人。",
        "许多受访者表示末班车发车时间太早。",
        "市议会将在明年春季决定是否扩大这项服务。",
        "由于推迟了仓库的施工，费用控制在预算之内。",
        "本章中的数字已与各地区的记录逐一核对。",
        "更多细节见报告末尾的表格。",
        "档案馆使用规则不作任何修改。",
        "委员会召开了八次会议，并公布了每次会议的记录。",
        "山区的降雨量是有记录以来最低的。",
        "两座桥梁经过加固，可以通行更重的车辆。",
        "新水表每小时通过无线电发送一次读数。",
    ];
}
