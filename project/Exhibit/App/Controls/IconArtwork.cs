using System.Windows.Media;

namespace Exhibit.App.Controls;

// The same hand-drawn silhouettes support the solid and the layered icon styles.
// Geometry is frozen once and remains independent of image size or theme.
internal sealed record IconGlyph(string Role,Geometry Body,Geometry? Cutout,Geometry? Detail,Geometry? Back);

internal static class IconArtwork
{
    private static Geometry Parse(string path)
    { var geometry=Geometry.Parse("F1 "+path);geometry.Freeze();return geometry; }
    private static Geometry? Optional(string? path)=>path is null?null:Parse(path);
    private static IconGlyph G(string role,string body,string? cutout=null,string? detail=null,string? back=null)
        =>new(role,Parse(body),Optional(cutout),Optional(detail),Optional(back));
    private static Geometry? Flip(Geometry? geometry)
    {
        if(geometry is null)return null;
        var copy=geometry.Clone();copy.Transform=new MatrixTransform(-1,0,0,1,24,0);copy.Freeze();return copy;
    }
    private static IconGlyph Mirror(IconGlyph glyph)=>new(glyph.Role,Flip(glyph.Body)!,Flip(glyph.Cutout),Flip(glyph.Detail),Flip(glyph.Back));
    private static readonly IReadOnlyDictionary<string,IconGlyph> Glyphs=Create();
    private static IReadOnlyDictionary<string,IconGlyph> Create()
    {
        var g=new Dictionary<string,IconGlyph>
        {
            ["Menu"]=G("Blue","M4,4 Q3,4 3,5.5 Q3,7 4.5,7 H19.5 Q21,7 21,5.5 Q21,4 19.5,4 Z M4.5,10.5 Q3,10.5 3,12 Q3,13.5 4.5,13.5 H19.5 Q21,13.5 21,12 Q21,10.5 19.5,10.5 Z M4.5,17 Q3,17 3,18.5 Q3,20 4.5,20 H19.5 Q21,20 21,18.5 Q21,17 19.5,17 Z"),
            ["Pages"]=G("Violet","M9,3 H19 Q21,3 21,5 V18 Q21,20 19,20 H9 Q7,20 7,18 V5 Q7,3 9,3 Z","M10,7 H18 V8.5 H10 Z M10,10.5 H18 V12 H10 Z M10,14 H16 V15.5 H10 Z",null,"M4,6 H7 V18 Q7,20 9,20 H17 V22 H5 Q3,22 3,20 V8 Q3,6 4,6 Z"),
            ["Album"]=G("Violet","M7,5 Q7,3 9,3 H20 Q22,3 22,5 V16 Q22,18 20,18 H9 Q7,18 7,16 Z","M9,6 H20 V15.5 H9 Z","M9,14 L12.5,10 L15,12.4 L17,10.5 L20,14.5 V16 H9 Z M18.2,7.3 A1.2,1.2 0 1 0 18.2,9.7 A1.2,1.2 0 1 0 18.2,7.3 Z","M4,7 H7 V16 Q7,18 9,18 H18 V20 H5 Q2,20 2,17 V9 Q2,7 4,7 Z"),
            ["Previous"]=G("Blue","M11,4 L3,11 Q2,12 3,13 L11,20 Q12,21 13,19.8 V14 H20 Q22,14 22,12 Q22,10 20,10 H13 V4.2 Q12,3 11,4 Z"),
            ["Next"]=G("Blue","M13,4 L21,11 Q22,12 21,13 L13,20 Q12,21 11,19.8 V14 H4 Q2,14 2,12 Q2,10 4,10 H11 V4.2 Q12,3 13,4 Z"),
            ["Present"]=G("Blue","M4,4 Q2,4 2,6 V16 Q2,18 4,18 H10.5 V20 H7.5 Q6.5,20 6.5,21 Q6.5,22 7.5,22 H16.5 Q17.5,22 17.5,21 Q17.5,20 16.5,20 H13.5 V18 H20 Q22,18 22,16 V6 Q22,4 20,4 Z","M4.5,6.5 H19.5 V15.5 H4.5 Z","M10,8 L15,11 L10,14 Z"),
            ["Move"]=G("Blue","M12,1.5 L8,5.5 H10.4 V10.4 H5.5 V8 L1.5,12 L5.5,16 V13.6 H10.4 V18.5 H8 L12,22.5 L16,18.5 H13.6 V13.6 H18.5 V16 L22.5,12 L18.5,8 V10.4 H13.6 V5.5 H16 Z"),
            ["Pen"]=G("Violet","M3,21 L4.3,15.5 L15.5,4.2 Q17.1,2.6 18.7,4.2 L20,5.5 Q21.5,7 20,8.6 L8.7,19.8 Z","M5.7,15.8 L8.3,18.4 L6.4,19.1 L4.9,19.6 Z M14,6 L16,4.2 L19.8,8 L18,10 Z","M5,21 L3,21 L3.5,19 Z"),
            ["Eraser"]=G("Pink","M3.2,13.5 L11.5,5.2 Q13,3.7 14.5,5.2 L20.2,10.9 Q21.7,12.4 20.2,13.9 L14,20 H8 Q7,20 6.3,19.3 L3.2,16.2 Q1.8,14.8 3.2,13.5 Z M14,20 H21 V21.7 H14 Z","M5,12 L9,8 L17.2,16.2 L14,19.4 H12.4 Z"),
            ["Undo"]=G("Blue","M9,4 L2,10 L9,16 V12.6 H14.7 Q19.5,12.6 19.7,18.7 Q22.5,14.5 20.2,10.8 Q18.5,8 14.2,8 H9 Z"),
            ["Redo"]=G("Blue","M15,4 L22,10 L15,16 V12.6 H9.3 Q4.5,12.6 4.3,18.7 Q1.5,14.5 3.8,10.8 Q5.5,8 9.8,8 H15 Z"),
            ["Timer"]=G("Blue","M9,1.5 H15 V3.5 H13 V5 A8.5,8.5 0 1 1 11,5 V3.5 H9 Z","M12,7 A6,6 0 1 0 12,19 A6,6 0 1 0 12,7 Z","M11.2,8.5 H12.8 V12 L15.5,13.7 L14.7,15 L11.2,12.9 Z"),
            ["Image"]=G("Blue","M4,3 Q2,3 2,5 V19 Q2,21 4,21 H20 Q22,21 22,19 V5 Q22,3 20,3 Z","M4.5,5.5 H19.5 V18.5 H4.5 Z","M4.5,17 L9.5,11.5 L13,15 L15.5,12.5 L19.5,17.2 V18.5 H4.5 Z M16.5,7 A1.4,1.4 0 1 0 16.5,9.8 A1.4,1.4 0 1 0 16.5,7 Z"),
            ["Camera"]=G("Blue","M4,6 H7 L8.5,3.5 H15.5 L17,6 H20 Q22,6 22,8 V19 Q22,21 20,21 H4 Q2,21 2,19 V8 Q2,6 4,6 Z","M12,8 A4.4,4.4 0 1 0 12,16.8 A4.4,4.4 0 1 0 12,8 Z","M12,10 A2.4,2.4 0 1 0 12,14.8 A2.4,2.4 0 1 0 12,10 Z M18.1,7.7 A1,1 0 1 0 18.1,9.7 A1,1 0 1 0 18.1,7.7 Z"),
            ["Video"]=G("Blue","M4,5 Q2,5 2,7 V17 Q2,19 4,19 H14 Q16,19 16,17 V15.8 L21,18.3 Q22,18.8 22,17.7 V6.3 Q22,5.2 21,5.7 L16,8.2 V7 Q16,5 14,5 Z","M5,8 H13 V16 H5 Z","M7.7,9.2 L11.7,12 L7.7,14.8 Z"),
            ["Adjust"]=G("Violet","M3,5 H21 V7 H3 Z M3,11 H21 V13 H3 Z M3,17 H21 V19 H3 Z","M8,3 A3,3 0 1 0 8,9 A3,3 0 1 0 8,3 Z M16,9 A3,3 0 1 0 16,15 A3,3 0 1 0 16,9 Z M10,15 A3,3 0 1 0 10,21 A3,3 0 1 0 10,15 Z","M8,4.2 A1.8,1.8 0 1 0 8,7.8 A1.8,1.8 0 1 0 8,4.2 Z M16,10.2 A1.8,1.8 0 1 0 16,13.8 A1.8,1.8 0 1 0 16,10.2 Z M10,16.2 A1.8,1.8 0 1 0 10,19.8 A1.8,1.8 0 1 0 10,16.2 Z"),
            ["Settings"]=G("Violet","M10,2 H14 L14.8,4.3 L16.6,5 L18.8,4 L21,6.2 L20,8.4 L20.7,10.2 L23,11 V14 L20.7,14.8 L20,16.6 L21,18.8 L18.8,21 L16.6,20 L14.8,20.7 L14,23 H10 L9.2,20.7 L7.4,20 L5.2,21 L3,18.8 L4,16.6 L3.3,14.8 L1,14 V11 L3.3,10.2 L4,8.4 L3,6.2 L5.2,4 L7.4,5 L9.2,4.3 Z","M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 Z"),
            ["Info"]=G("Blue","M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z","M11,10 H13 V18 H11 Z M12,5.5 A1.3,1.3 0 1 0 12,8.1 A1.3,1.3 0 1 0 12,5.5 Z"),
            ["Minimize"]=G("Blue","M4,4 Q2,4 2,6 V18 Q2,20 4,20 H20 Q22,20 22,18 V6 Q22,4 20,4 Z","M4.5,7 H19.5 V17.5 H4.5 Z","M7,13 H17 V15 H7 Z"),
            ["Exit"]=G("Pink","M4,3 Q2,3 2,5 V19 Q2,21 4,21 H11 V18.5 H5 V5.5 H11 V3 Z M13,5 L21,11 Q22,12 21,13 L13,19 V14 H7 V10 H13 Z"),
            ["Collapse"]=G("Blue","M4,8 L12,16 L20,8 L18,6 L12,12 L6,6 Z"),
            ["Expand"]=G("Blue","M4,16 L12,8 L20,16 L18,18 L12,12 L6,18 Z"),
            ["Grip"]=G("Blue","M7,5 A1.3,1.3 0 1 0 7,7.6 A1.3,1.3 0 1 0 7,5 Z M12,5 A1.3,1.3 0 1 0 12,7.6 A1.3,1.3 0 1 0 12,5 Z M17,5 A1.3,1.3 0 1 0 17,7.6 A1.3,1.3 0 1 0 17,5 Z M7,10.7 A1.3,1.3 0 1 0 7,13.3 A1.3,1.3 0 1 0 7,10.7 Z M12,10.7 A1.3,1.3 0 1 0 12,13.3 A1.3,1.3 0 1 0 12,10.7 Z M17,10.7 A1.3,1.3 0 1 0 17,13.3 A1.3,1.3 0 1 0 17,10.7 Z M7,16.4 A1.3,1.3 0 1 0 7,19 A1.3,1.3 0 1 0 7,16.4 Z M12,16.4 A1.3,1.3 0 1 0 12,19 A1.3,1.3 0 1 0 12,16.4 Z M17,16.4 A1.3,1.3 0 1 0 17,19 A1.3,1.3 0 1 0 17,16.4 Z"),
            ["Folder"]=G("Blue","M3,5 Q2,5 2,7 V18 Q2,20 4,20 H20 Q22,20 22,18 V8 Q22,6 20,6 H12 L10,4 H4 Q3,4 3,5 Z","M4.5,9 H19.5 V17.5 H4.5 Z"),
            ["OpenFolder"]=G("Blue","M3,6 Q2,6 2,8 V17 L4,20 H19 L22,11 H7 L5,17 V8 H11 L13,9 H20 V7 H13 L11,5 H4 Q3,5 3,6 Z","M8.5,13 H19 L17.5,17.5 H7 Z"),
            ["Import"]=G("Blue","M3,15 H6 V18 H18 V15 H21 V19 Q21,21 19,21 H5 Q3,21 3,19 Z M10.3,2 H13.7 V10 L16.4,7.5 L18.5,9.6 L12,16 L5.5,9.6 L7.6,7.5 L10.3,10 Z"),
            ["Export"]=G("Violet","M3,15 H6 V18 H18 V15 H21 V19 Q21,21 19,21 H5 Q3,21 3,19 Z M10.3,16 H13.7 V8 L16.4,10.5 L18.5,8.4 L12,2 L5.5,8.4 L7.6,10.5 L10.3,8 Z"),
            ["Remove"]=G("Pink","M4,5 H20 V7 H4 Z M9,2 H15 L16,4 H8 Z M6,8 H18 L17,20 Q17,22 15,22 H9 Q7,22 7,20 Z","M9,10 H10.5 V18.5 H9 Z M13.5,10 H15 V18.5 H13.5 Z"),
            ["Select"]=G("Violet","M7,4 Q5,4 5,6 V18 Q5,20 7,20 H19 Q21,20 21,18 V6 Q21,4 19,4 Z","M8,7 H18 V17 H8 Z","M8.7,11.6 L11.1,14 L16,9 L17.3,10.3 L11.1,16.5 L7.4,12.9 Z","M3,7 H5 V18 Q5,20 7,20 H17 V22 H4 Q2,22 2,20 V9 Q2,7 3,7 Z"),
            ["MultiSelect"]=G("Violet","M3,3 H10 V5 H5 V10 H3 Z M14,3 H21 V10 H19 V5 H14 Z M3,14 H5 V19 H10 V21 H3 Z M19,14 H21 V21 H14 V19 H19 Z M8,8 H16 V16 H8 Z","M10,10 H14 V14 H10 Z"),
            ["Fullscreen"]=G("Blue","M2,2 H9 V5 H5 V9 H2 Z M15,2 H22 V9 H19 V5 H15 Z M19,15 H22 V22 H15 V19 H19 Z M2,15 H5 V19 H9 V22 H2 Z"),
            ["Window"]=G("Blue","M4,3 Q2,3 2,5 V19 Q2,21 4,21 H20 Q22,21 22,19 V5 Q22,3 20,3 Z","M4.5,8 H19.5 V18.5 H4.5 Z","M5,5 H7 V6.5 H5 Z M8.5,5 H10.5 V6.5 H8.5 Z"),
            ["RotateRight"]=G("Blue","M18,3 V8 H13 L15.1,5.9 A7.5,7.5 0 1 0 19.2,13 H22 A10,10 0 1 1 17.1,4.2 Z M17,2 H22 V8 H17 Z"),
            ["Lock"]=G("Violet","M7,9 V7 A5,5 0 0 1 17,7 V9 H18 Q20,9 20,11 V19 Q20,21 18,21 H6 Q4,21 4,19 V11 Q4,9 6,9 Z","M9,9 H15 V7 A3,3 0 0 0 9,7 Z M12,12 A1.5,1.5 0 1 0 12,15 A1.5,1.5 0 1 0 12,12 Z M11.3,14 H12.7 V18 H11.3 Z"),
            ["Focus"]=G("Blue","M2,2 H8 V4.5 H4.5 V8 H2 Z M16,2 H22 V8 H19.5 V4.5 H16 Z M19.5,16 H22 V22 H16 V19.5 H19.5 Z M2,16 H4.5 V19.5 H8 V22 H2 Z M12,6 A6,6 0 1 0 12,18 A6,6 0 1 0 12,6 Z","M12,8.5 A3.5,3.5 0 1 0 12,15.5 A3.5,3.5 0 1 0 12,8.5 Z","M12,10.5 A1.5,1.5 0 1 0 12,13.5 A1.5,1.5 0 1 0 12,10.5 Z"),
            ["Scan"]=G("Blue","M2,2 H8 V4.5 H4.5 V8 H2 Z M16,2 H22 V8 H19.5 V4.5 H16 Z M19.5,16 H22 V22 H16 V19.5 H19.5 Z M2,16 H4.5 V19.5 H8 V22 H2 Z M7,5.5 H17 V18.5 H7 Z","M8.5,7 H15.5 V17 H8.5 Z","M9.5,9 H14.5 V10 H9.5 Z M9.5,11.5 H14.5 V12.5 H9.5 Z M9.5,14 H13 V15 H9.5 Z"),
            ["Palette"]=G("Violet","M12,2 Q4,2 2.5,9 Q1,16.5 7,20 Q9,21.3 11.5,21 Q14,20.6 13.2,18.2 Q12.6,16 15,15.5 H17 Q21.5,15.5 21.5,11 Q21.5,3 12,2 Z","M7.2,8 A1.3,1.3 0 1 0 7.2,10.6 A1.3,1.3 0 1 0 7.2,8 Z M11.5,5.5 A1.3,1.3 0 1 0 11.5,8.1 A1.3,1.3 0 1 0 11.5,5.5 Z M16.1,7 A1.3,1.3 0 1 0 16.1,9.6 A1.3,1.3 0 1 0 16.1,7 Z"),
            ["Sound"]=G("Violet","M3,9 H7 L13,4 V20 L7,15 H3 Z M16,8 Q20,12 16,16 L17.5,17.5 Q23,12 17.5,6.5 Z M19,4 Q26,12 19,20 L20.5,21.3 Q29,12 20.5,2.7 Z","M5,11 H8 L10.5,8.8 V15.2 L8,13 H5 Z"),
            ["Check"]=G("Blue","M3,12 L9,18 L21,6 L19,4 L9,14 L5,10 Z"),
            ["Exposure"]=G("Blue","M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z","M12,5 A7,7 0 0 1 12,19 Z","M11,7 H13 V11 H17 V13 H13 V17 H11 V13 H7 V11 H11 Z")
        };
        g["RotateLeft"]=Mirror(g["RotateRight"]);g["Rotate"]=g["RotateRight"];
        return g;
    }
    public static bool TryGet(string kind,out IconGlyph glyph)=>Glyphs.TryGetValue(kind,out glyph!);
}
