using System;
using System.Windows;
using System.Windows.Media;
namespace Scout;
internal static class BrandArt
{
    internal const string Body="M128 12 C142 12 148 54 168 80 C186 100 210 104 236 117 C252 126 252 132 236 141 C210 154 186 158 168 178 C148 204 142 244 128 244 C114 244 108 202 88 178 C70 158 50 154 24 141 C8 132 8 126 24 117 C50 104 70 100 88 80 C108 54 114 12 128 12 Z";
    internal static Brush Paint(string color) => (Brush)new BrushConverter().ConvertFromString(color switch{"ShellViolet"=>"#8C79FF","Cyan"=>"#46D9EE","Violet"=>"#B98AFF","Amber"=>"#FFC05A","Coral"=>"#FF887E",_=>"#429CFF"})!;
    internal static ImageSource Vector(string color)
    {
        var paint=color switch{"ShellViolet"=>"#8C79FF","Cyan"=>"#46D9EE","Violet"=>"#B98AFF","Amber"=>"#FFC05A","Coral"=>"#FF887E",_=>"#429CFF"};
        var group=new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent,null,new RectangleGeometry(new Rect(0,0,256,256))));
        group.Children.Add(new GeometryDrawing((Brush)new BrushConverter().ConvertFromString(paint)!,null,Geometry.Parse(Body)));
        var eyes=new GeometryGroup();eyes.Children.Add(new RectangleGeometry(new Rect(101,106,17,42),8.5,8.5));eyes.Children.Add(new RectangleGeometry(new Rect(138,106,17,42),8.5,8.5));
        group.Children.Add(new GeometryDrawing((Brush)new BrushConverter().ConvertFromString("#172333")!,null,eyes));
        group.Freeze();var image=new DrawingImage(group);image.Freeze();return image;
    }
}
