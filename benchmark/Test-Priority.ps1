$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Get-Content -LiteralPath "$root\InputPriority.cs" -Raw -Encoding utf8
$source += @'
internal sealed class UserMessage : Exception {internal UserMessage(string s) : base(s) {}}
internal static class Native
{
    internal struct Point {internal int X,Y;}
    internal static IntPtr GetForegroundWindow() {throw new NotSupportedException();}
    internal static short GetAsyncKeyState(int key) {throw new NotSupportedException();}
}
public static class OfflinePriority
{
    static void Check(InputPriority.Decision actual, InputPriority.Decision expected, string name)
    {
        if (actual != expected) throw new Exception(name + " got " + actual);
    }
    public static void Run()
    {
        InputPriority.Sample start = new InputPriority.Sample {Tick=100, Cursor=new Native.Point{X=20,Y=50}};
        InputPriority.Sample held = start, moved = start, typed = start, wrap = start;
        held.Held = true;
        moved.Cursor.X++;
        typed.Tick++;
        wrap.Tick = UInt32.MaxValue-999;
        Check(InputPriority.Evaluate(start,null,null,1599,0),InputPriority.Decision.Wait,"recent activity");
        Check(InputPriority.Evaluate(start,null,null,1600,0),InputPriority.Decision.Ready,"idle boundary");
        Check(InputPriority.Evaluate(held,null,start,5100,4000),InputPriority.Decision.Busy,"held at deadline");
        Check(InputPriority.Evaluate(typed,null,start,102,4000),InputPriority.Decision.Busy,"busy at deadline");
        Check(InputPriority.Evaluate(start,null,start,110,0),InputPriority.Decision.Ready,"own input");
        Check(InputPriority.Evaluate(moved,null,start,110,0),InputPriority.Decision.Wait,"move after own input");
        Check(InputPriority.Evaluate(start,start,null,110,0),InputPriority.Decision.Ready,"unchanged");
        Check(InputPriority.Evaluate(moved,start,null,110,0),InputPriority.Decision.Interrupted,"same tick movement");
        Check(InputPriority.Evaluate(typed,start,null,110,0),InputPriority.Decision.Interrupted,"keyboard");
        Check(InputPriority.Evaluate(held,start,null,110,0),InputPriority.Decision.Interrupted,"held during execution");
        Check(InputPriority.Evaluate(wrap,null,null,500,0),InputPriority.Decision.Ready,"clock wrap");
    }
}
'@
Add-Type -TypeDefinition $source
[OfflinePriority]::Run()
Write-Output "11 offline input priority checks passed"
