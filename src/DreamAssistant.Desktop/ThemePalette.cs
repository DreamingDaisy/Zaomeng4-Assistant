using System.Windows;
using System.Windows.Media;

namespace DreamAssistant.Desktop;

public static class ThemePalette
{
    private static readonly (string Key, string Dark, string Light)[] Tokens =
    [
        ("CanvasBrush", "#111214", "#F5F2EB"),
        ("TitleBarBrush", "#141518", "#EFECE4"),
        ("SegmentedTrackBrush", "#131519", "#E8E3D9"),
        ("NavHoverBrush", "#1E2128", "#E5E0D6"),
        ("NavBrush", "#15161A", "#EDE9E0"),
        ("CardBrush", "#191B1F", "#FCFBF8"),
        ("ElevatedBrush", "#202329", "#F4F0E7"),
        ("HoverBrush", "#242830", "#EBE6DC"),
        ("SelectedBrush", "#272119", "#F6EAE7"),
        ("LineBrush", "#272A30", "#E2DDD3"),
        ("StrongLineBrush", "#353942", "#CFC8BC"),
        ("TextBrush", "#ECE9E2", "#1F1C18"),
        ("MutedBrush", "#9A968E", "#6A645B"),
        ("DimBrush", "#69665F", "#968F84"),
        ("AccentBrush", "#CFA15A", "#A63A2E"),
        ("AccentHoverBrush", "#DFB36E", "#BA4538"),
        ("AccentPressedBrush", "#B78942", "#8C2E24"),
        ("CheckMarkBrush", "#15120C", "#FCFBF8"),
        ("PrimaryTextBrush", "#F3E1BC", "#7E1E16"),
        ("PrimaryGlassBackingBrush", "#50000000", "#00000000"),
        ("PrimaryGlassKeycapBrush", "#12FFFFFF", "#45FFFFFF"),
        ("TintBrush", "#292319", "#F5E5E2"),
        ("TintBorderBrush", "#524227", "#DFB3AC"),
        ("ErrorBrush", "#D86757", "#B5382B"),
        ("ErrorTintBrush", "#2B1B19", "#F8E5E3"),
        ("SuccessBrush", "#62B388", "#2D7A56"),
        ("SuccessTintBrush", "#17261F", "#E3F1EA"),
        ("WarningBrush", "#E09A48", "#B86D1B"),
        ("BrandStartBrush", "#CFA15A", "#BA4538"),
        ("BrandEndBrush", "#A63A2E", "#8C2E24"),
        ("BrandCutoutBrush", "#161411", "#953024"),
        ("BrandTextBrush", "#FCFBF8", "#FCFBF8"),
    ];

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    private static Dictionary<string, Brush> Create(bool light)
    {
        var brushes = Tokens.ToDictionary(t => t.Key, t => (Brush)Solid(light ? t.Light : t.Dark));
        brushes.Add("CardSurfaceBrush", Gradient(light ? "#FFFFFF" : "#1C1F24", light ? "#FAF7F1" : "#17191D"));
        brushes.Add("HeroSurfaceBrush", Gradient(light ? "#FDF6EB" : "#221D16", light ? "#FAF7F1" : "#181A1F", diagonal: true));
        brushes.Add("PrimaryGlassFillBrush", light ? Gradient("#2EB84538", "#1B982E23", middle: "#21B84538") : Gradient("#2FD1A256", "#22946C2D", middle: "#28B88A40"));
        brushes.Add("PrimaryGlassHoverFillBrush", light ? Gradient("#36CC5545", "#26AF382A", middle: "#25BB4035") : Gradient("#3FDDB066", "#2EA87D38", middle: "#36C4964B"));
        brushes.Add("PrimaryGlassPressedFillBrush", light ? Gradient("#39AF362C", "#33A12F22", middle: "#23A63526") : Gradient("#28A3762E", "#24875E24", middle: "#26966A29"));
        brushes.Add("PrimaryGlassBorderBrush", light ? Gradient("#D8FFFFFF", "#92B54A38", middle: "#6ABB5E4E") : Gradient("#78DDB268", "#428C6730", middle: "#58AC813F"));
        brushes.Add("PrimaryGlassHoverBorderBrush", light ? Gradient("#FFFFFFFF", "#C4B74132", middle: "#92C8604D") : Gradient("#A6EAC27A", "#64AE843E", middle: "#80CB9D50"));
        brushes.Add("PrimaryGlassSheenBrush", light ? Gradient("#68FFFFFF", "#00FFFFFF", middle: "#18FFFFFF", middleOffset: 0.42) : Gradient("#16FFF5DC", "#00FFFFFF", middle: "#06FFF5DC", middleOffset: 0.38));
        brushes.Add("PrimaryGlassRefractionBrush", light ? Gradient("#00C85245", "#14C85245") : Gradient("#00FFDF9E", "#0DFFDF9E"));
        brushes.Add("TopHighlightBrush", Gradient(light ? "#FFFFFF" : "#443D32", light ? "#DDD6C9" : "#262930"));
        brushes.Add("BrandSealBgBrush", Gradient(light ? "#B94336" : "#262119", light ? "#8C2C21" : "#131210"));
        brushes.Add("BrandSealRimBrush", Gradient(light ? "#F3CFC8" : "#EAC784", light ? "#732118" : "#8C682F"));
        brushes.Add("BrandMarkBrush", Gradient(light ? "#FFFDF9" : "#F3D496", light ? "#F4DEC6" : "#C39042"));
        return brushes;

        static LinearGradientBrush Gradient(string start, string end, bool diagonal = false, string? middle = null, double middleOffset = 0.5)
        {
            var gradient = new LinearGradientBrush(Parse(start), Parse(end), new Point(0, 0), new Point(diagonal ? 1 : 0, 1));
            if (middle != null) gradient.GradientStops.Insert(1, new GradientStop(Parse(middle), middleOffset));
            gradient.Freeze();
            return gradient;
        }
    }

    private static readonly Dictionary<string, Brush> Dark = Create(false);
    private static readonly Dictionary<string, Brush> Light = Create(true);

    internal static IReadOnlyDictionary<string, Brush> Preview(string theme) => theme == "light" ? Light : Dark;

    public static void Apply(string theme)
    {
        var resources = Application.Current.Resources;
        foreach (var (key, brush) in Preview(theme))
            resources[key] = brush;
        var purple = RarityColors(theme, "紫");
        resources["PurpleTierFill"] = purple.Background;
        resources["PurpleTierText"] = purple.Foreground;
        resources["PurpleTierLine"] = purple.Dot;
    }

    private static (Brush, Brush, Brush) Tier(string dot, string text, string background) =>
        (Solid(dot), Solid(text), Solid(background));

    private static readonly (Brush, Brush, Brush)[] DarkTiers =
    [
        Tier("#9DA3AE", "#C5C9D2", "#22252B"),
        Tier("#5EC282", "#8CE0A9", "#18291F"),
        Tier("#61A6F5", "#8DC2FA", "#182433"),
        Tier("#B488F2", "#CEA9FA", "#241C33"),
        Tier("#E89B4B", "#F4BA7D", "#2E2216"),
        Tier("#E36B74", "#F4989F", "#2E191C"),
        Tier("#E5BC4A", "#F6D77B", "#2C2514")
    ];
    private static readonly (Brush, Brush, Brush)[] LightTiers =
    [
        Tier("#7B828E", "#525864", "#E9EBEF"),
        Tier("#2A8A4E", "#1F6E3C", "#E2F3E8"),
        Tier("#2870CC", "#1E59A6", "#E4EFFC"),
        Tier("#7D44C7", "#6831B3", "#EFE7FA"),
        Tier("#C46D1A", "#A3560D", "#FAEDE0"),
        Tier("#B93A47", "#9E2734", "#FAE5E7"),
        Tier("#B08312", "#8A6508", "#F9F1D8")
    ];

    public static (Brush Dot, Brush Foreground, Brush Background) RarityColors(string theme, string rarityKey)
    {
        int index = rarityKey switch
        {
            "优秀（绿）" or "优秀" or "绿" or "绿色" or "雪鸟之羽（优秀·绿）" => 1,
            "精良（蓝）" or "精良" or "蓝" or "蓝色" or "蓝凫之羽（精良·蓝）" => 2,
            "史诗（紫）" or "史诗" or "紫" or "紫色" or "紫燕之羽（史诗·紫）" => 3,
            "传说（橙）" or "传说" or "橙" or "橙色" or "赤乌之羽（上古·橙）" => 4,
            "金鹏之羽（传说·金）" or "金" or "金色" => 6,
            "冥夜" or "邪灵" or "高阶" or "红紫" or "神器" or "上古" or "灵器" or "魂器" or
                "深渊" or "血咒" or "幽冥" or "欲劫" or "妄魇" or "彤鹤之羽（神器·红）" or "红" or "红色" => 5,
            _ => 0 // 普通 / 白
        };
        return (theme == "light" ? LightTiers : DarkTiers)[index];
    }
}
