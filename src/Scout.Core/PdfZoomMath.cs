namespace Scout.Core;

/// <summary>PDF viewport math in device independent pixels; no input or rendering dependencies.</summary>
public static class PdfZoomMath
{
    public const double Minimum=.5,Maximum=2.5;
    public static double Clamp(double zoom)=>double.IsFinite(zoom)?Math.Clamp(zoom,Minimum,Maximum):1;
    // Use the fractional delta: precision touchpads do not have mouse-wheel notches.
    public static double FromWheel(double zoom,int delta)=>Clamp(Clamp(zoom)*Math.Exp(Math.Clamp(delta/120.0,-8,8)*.12));
    public static double Fraction(double pointer,double pageOrigin,double pageExtent)=>Math.Clamp((pointer-pageOrigin)/Math.Max(1,pageExtent),0,1);
    public static double AnchoredOffset(double offset,double pageOrigin,double fraction,double pageExtent,double pointer)=>Math.Max(0,offset+pageOrigin+Math.Clamp(fraction,0,1)*pageExtent-pointer);
    public static int LowSignedWord(long value)=>unchecked((short)(value&0xffff));
    public static int HighSignedWord(long value)=>unchecked((short)((value>>16)&0xffff));
}
