$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$states = Get-Content "$root\Feedback.cs" -Encoding utf8 | Where-Object { $_.StartsWith("internal enum Pose ") }
$motion = Get-Content "$root\PetMotion.cs" -Encoding utf8 -Raw
$source = $states + [Environment]::NewLine + $motion + @'
public static class MotionChecks
{
    public static int Run()
    {
        int count = 0;
        foreach (Pose a in System.Enum.GetValues(typeof(Pose)))
        foreach (Pose b in System.Enum.GetValues(typeof(Pose)))
        {
            if (a == b) continue;
            PetMotion motion = new PetMotion();
            motion.Advance(a,0);
            Drawing[] frames = {Drawing.Prop,Drawing.Ready,Drawing.Blink,Drawing.Ready,Drawing.Prop,Drawing.State};
            for (int i=0; i<frames.Length; i++)
            {
                motion.Advance(b,60*(i+1));
                if (motion.Drawing != frames[i] || motion.Pose != (i < 3 ? a : b))
                    throw new System.Exception(a + " to " + b + " frame " + i);
            }
            if (motion.Moving(b)) throw new System.Exception("did not settle");
            count++;
        }
        PetMotion change = new PetMotion();
        change.Advance(Pose.Type,0);
        change.Advance(Pose.Click,60);
        change.Advance(Pose.Error,120);
        change.Advance(Pose.Pause,180);
        change.Advance(Pose.Pause,240);
        if (change.Pose != Pose.Pause || change.Drawing != Drawing.Ready)
            throw new System.Exception("stale destination");
        return count;
    }
}
'@
Add-Type -TypeDefinition $source
Write-Output "$([MotionChecks]::Run()) directed transitions and interrupted motion checked."
