internal enum Drawing { Blink, Ready, Prop, State }

internal sealed class PetMotion
{
    const int ActionMs = 60, BlinkMs = 48, UrgentMs = 38;
    internal Drawing Drawing;
    internal Pose Pose;
    internal long Started;
    long next;
    bool initialized;
    internal bool Moving(Pose target) { return Pose != target || Drawing != Drawing.State; }

    // 每次从已显示的那张画继续。目标反复变化时，收爪到一半也能原路返回。
    internal void Advance(Pose target, long now)
    {
        if (!initialized)
        {
            Pose = target;
            Drawing = Drawing.State;
            Started = now;
            initialized = true;
            return;
        }
        if (now < next || !Moving(target)) return;
        if (Drawing == Drawing.Blink) Pose = target;
        if (target == Pose) Drawing++;
        else Drawing--;
        Started = now;
        next = now + (Drawing == Drawing.Blink ? BlinkMs :
            target == Pose.Pause || target == Pose.Error ? UrgentMs : ActionMs);
    }
}
