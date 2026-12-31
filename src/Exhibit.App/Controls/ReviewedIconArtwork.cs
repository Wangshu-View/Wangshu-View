using System.Windows.Media;
namespace Exhibit.App.Controls;
internal static class ReviewedIconArtwork
{
    private sealed record Draft(string Body, string? Interior = null, string? Details = null, string? Back = null, string Role = "Blue");
    private static readonly Dictionary<string, Draft> Drafts = new(){
        ["Menu"] = new("M4,5 Q3,5 3,6 Q3,7 4,7 H20 Q21,7 21,6 Q21,5 20,5 Z M4,11 Q3,11 3,12 Q3,13 4,13 H20 Q21,13 21,12 Q21,11 20,11 Z M4,17 Q3,17 3,18 Q3,19 4,19 H20 Q21,19 21,18 Q21,17 20,17 Z"),
        ["Pages"] = new("M8,3 H19 Q21,3 21,5 V18 Q21,20 19,20 H8 Q6,20 6,18 V5 Q6,3 8,3 Z", "M8,5 H19 V18 H8 Z", "M10,8 H17 V9.5 H10 Z M10,11.5 H17 V13 H10 Z M10,15 H15 V16.5 H10 Z", "M3,6 H6 V18 Q6,20 8,20 H17 V22 H4 Q2,22 2,20 V7 Q2,6 3,6 Z", "Violet"),
        ["Move"] = new("M5.5,11 V5.8 Q5.5,3.6 7.5,3.6 Q8.5,3.6 9,4.4 V4 Q9,1.9 11,1.9 Q12.2,1.9 12.7,3 Q13.2,2.3 14.4,2.3 Q16.3,2.3 16.3,4.3 V5.3 Q16.9,4.8 17.9,4.8 Q20,4.8 20,7 V13.6 Q20,16.4 18.5,18.3 L16,21.7 H8.1 L3.5,16.4 Q2.2,14.8 2.5,13.1 Q2.8,11.4 4.3,11.1 Q4.9,10.9 5.5,11 Z", "M7.2,11.8 V5.9 Q7.2,5.1 7.7,5.1 Q8.2,5.1 8.2,5.9 V10 H9.8 V4.1 Q9.8,3.4 10.5,3.4 Q11.2,3.4 11.2,4.1 V9.7 H12.8 V4.5 Q12.8,3.8 13.5,3.8 Q14.2,3.8 14.2,4.5 V10 H15.8 V7 Q15.8,6.3 16.6,6.3 Q17.4,6.3 17.4,7 V13.5 Q17.4,16 16.2,17.6 L14.4,20 H9 L4.8,15.2 Q4,14.3 4.2,13.5 Q4.4,12.8 5.1,12.8 Q5.8,12.8 6.6,14 L7.2,14.8 Z", null, null, "Violet"),
        ["Pen"] = new("M3,20.8 L4.3,15.3 L15.2,4.4 Q17,2.6 18.7,4.2 L20,5.5 Q21.6,7.1 19.9,8.8 L9,19.7 Z", "M6,15.5 L15.5,6 L18.3,8.8 L8.8,18.3 Z", "M4,20 L6.8,19.4 L4.6,17.2 Z", null, "Violet"),
        ["Eraser"] = new("M3,13.6 L11.3,5.3 Q13.1,3.5 14.9,5.3 L20.1,10.5 Q21.9,12.3 20.1,14.1 L14,20.2 H8.3 Q7.2,20.2 6.4,19.4 L3,16 Q1.8,14.8 3,13.6 Z M14.3,20 H21 V21.7 H14.3 Z", "M4.7,13.6 L12.4,5.9 Q13.2,5.1 14,5.9 L19.5,11.4 Q20.3,12.2 19.5,13 L13.3,19.1 H8.5 Q8.1,19.1 7.8,18.8 L4.7,15.7 Q3.7,14.7 4.7,13.6 Z", null, null, "Pink"),
        ["Video"] = new("M4,5 Q2,5 2,7 V17 Q2,19 4,19 H15 Q17,19 17,17 V15.7 L21,18 Q22,18.6 22,17.4 V6.6 Q22,5.4 21,6 L17,8.3 V7 Q17,5 15,5 Z", "M4,7 H15 V17 H4 Z M17,10.2 L20,8.5 V15.5 L17,13.8 Z", "M8,8.5 L13.3,12 L8,15.5 Z"),
        ["Camera"] = new("M4,6 H7.2 L8.5,3.8 H15.5 L16.8,6 H20 Q22,6 22,8 V18.7 Q22,20.7 20,20.7 H4 Q2,20.7 2,18.7 V8 Q2,6 4,6 Z", "M4,8 H20 V18.7 H4 Z", "M12,8.5 A4.3,4.3 0 1 0 12,17.1 A4.3,4.3 0 1 0 12,8.5 Z M18,8.7 A1,1 0 1 0 18,10.7 A1,1 0 1 0 18,8.7 Z", null, "Blue"),
        ["Focus"] = new("M2,2 H8 V4 H4 V8 H2 Z M16,2 H22 V8 H20 V4 H16 Z M20,16 H22 V22 H16 V20 H20 Z M2,16 H4 V20 H8 V22 H2 Z M12,6 A6,6 0 1 0 12,18 A6,6 0 1 0 12,6 Z", "M12,8.3 A3.7,3.7 0 1 0 12,15.7 A3.7,3.7 0 1 0 12,8.3 Z", "M12,10.5 A1.5,1.5 0 1 0 12,13.5 A1.5,1.5 0 1 0 12,10.5 Z"),
        ["Undo"] = new("M8.8,5 L2.8,10.5 L8.8,16 V12.7 H14 Q18.8,12.7 19.8,17.4 Q21.1,14.2 19.3,11.6 Q17.6,9.3 14,9.3 H8.8 Z"),
        ["Select"] = new("M5,3 H19 Q21,3 21,5 V19 Q21,21 19,21 H5 Q3,21 3,19 V5 Q3,3 5,3 Z", "M5,5 H19 V19 H5 Z", "M6.8,11.8 L10.3,15.2 L17.5,8 L16,6.6 L10.3,12.3 L8.3,10.3 Z", null, "Violet")
    };
    private static Geometry? Parse(string? path){if(path is null)return null;var g=Geometry.Parse("F1 "+path);g.Freeze();return g;}
    private static readonly IReadOnlyDictionary<string,IconGlyph> Icons=Create();
    private static IReadOnlyDictionary<string,IconGlyph> Create()
    {
        // One slender diagonal seam near the working end, keeping the eraser body uniform.
        Drafts["Eraser"]=Drafts["Eraser"] with { Details="M5.5,11.1 L6.4,10.2 L14.7,18.5 L13.8,19.4 Z" };
        // A small nib and rear cap ring are large enough to survive the actual button size.
        Drafts["Pen"]=Drafts["Pen"] with { Details="M4,20 L6.8,19.4 L4.6,17.2 Z M5.5,14.2 L6.4,13.3 L10.1,17 L9.2,17.9 Z M14.4,5.2 L15.4,4.4 L19.6,8.6 L18.7,9.5 Z" };
        // The upper bump shares the same filled interior and one continuous outer contour.
        Drafts["Camera"]=Drafts["Camera"] with { Interior="M4,8 H8.4 L9.5,5.3 H14.5 L15.6,8 H20 V18.7 H4 Z" };
        Drafts["Video"]=Drafts["Video"] with { Details=null };
        Drafts["Undo"]=Drafts["Undo"] with { Body="M9.1,4.6 L2.7,10.4 L9.1,16 V12.7 H13.3 C17.1,12.7 19.2,14.9 19.1,19 C21.6,16.8 21.5,13 19,10.8 C17.2,9.2 14.9,8.6 12.3,8.6 H9.1 Z" };
        return Build();
    }
    private static IReadOnlyDictionary<string,IconGlyph> Build()
    { return Drafts.ToDictionary(pair=>pair.Key,pair=>new IconGlyph(pair.Value.Role,Parse(pair.Value.Body)!,Parse(pair.Value.Interior),Parse(pair.Value.Details),Parse(pair.Value.Back))); }
    public static bool TryGet(string key,out IconGlyph glyph)=>Icons.TryGetValue(key,out glyph!);
}
