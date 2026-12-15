using System;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

// 枚举顺序与 v3 原图九宫格一致。
internal enum Pose { Idle, Locate, Click, Type, Wait, Confirm, Pause, Done, Error }

internal sealed class PetFrame
{
    internal readonly Pose State;
    internal readonly string Label;
    internal readonly int Step, Total;
    internal PetFrame(Pose state, string label, int step = 0, int total = 0)
    {
        State = state;
        Label = label;
        Step = step;
        Total = total;
    }
}

internal static class Feedback
{
    // 一次工具调用在一个工作线程上同步执行。渲染线程只收到状态和数字。
    [ThreadStatic] static bool tracking;
    [ThreadStatic] static int step;
    [ThreadStatic] static int total;
    [ThreadStatic] static string pause;
    [ThreadStatic] static Map[] actions;
    internal static readonly bool Enabled = Environment.GetEnvironmentVariable("SWIFTDESK_PET") != "0";

    internal static void Confirm()
    {
        if (Enabled) PetWindow.Publish(new PetFrame(Pose.Confirm, "待确认"));
    }

    internal static void CancelConfirm()
    {
        if (Enabled) PetWindow.Publish(new PetFrame(Pose.Pause, "已取消"), true);
    }

    internal static void Begin(Request request)
    {
        if (!Enabled || request.Tool == Tool.metrics || request.Tool == Tool.status || request.Target == Workspace.child) return;
        tracking = true;
        step = total = 0;
        if (request.Tool == Tool.web)
        {
            object steps;
            if (request.Web.TryGetValue("steps",out steps))
            {
                actions = (Map[])steps;
                total = actions.Length;
                request.Web["progress"] = true;
                Show(Pose.Locate,"连接网页");
            }
            else if ((string)request.Web["command"] == "open") Show(Pose.Wait,"打开网页");
            else Show(Pose.Locate,"浏览器");
        }
        else Show(Pose.Locate, request.Tool == Tool.inspect ? "读取窗口" : "定位窗口");
    }

    internal static void Show(Pose state, string label)
    {
        if (tracking && pause == null) PetWindow.Publish(new PetFrame(state,label,step,total));
    }

    internal static void DesktopStep(Operation op, int number, int count)
    {
        if (!tracking) return;
        step = number;
        total = count;
        switch (op)
        {
            case Operation.wait: Show(Pose.Wait,"等待控件"); break;
            case Operation.key: Show(Pose.Type,"按键"); break;
            case Operation.type: Show(Pose.Type,"输入"); break;
            case Operation.click: Show(Pose.Click,"点击"); break;
            case Operation.doubleClick: Show(Pose.Click,"双击"); break;
            case Operation.scroll: Show(Pose.Click,"滚动"); break;
            default: Show(Pose.Locate,"定位控件"); break;
        }
    }

    // 进度帧只携带从 1 开始的序号，负值表示该步正在等待页面。
    internal static bool Progress(Map reply)
    {
        object index;
        if (!reply.TryGetValue("swiftProgress",out index)) return false;
        int number = (int)index;
        if (!tracking || actions == null || number == 0 || number < -total || number > total) return true;
        step = Math.Abs(number);
        if (number < 0) Show(Pose.Wait,"等待页面");
        else switch ((string)actions[step-1]["op"])
        {
            case "fill": Show(Pose.Type,"网页填写"); break;
            case "visit":
            case "select":
            case "click": Show(Pose.Click,"网页点击"); break;
            case "wait": Show(Pose.Wait,"等待页面"); break;
            default: Show(Pose.Locate,"读取网页"); break;
        }
        return true;
    }

    internal static void Pause(string label)
    {
        if (!tracking || pause != null) return;
        pause = label;
        PetWindow.Publish(new PetFrame(Pose.Pause,label,step,total));
    }

    internal static void Finish(bool failed, bool cancelled)
    {
        if (!tracking) return;
        if (cancelled && pause == null) pause = "已取消";
        PetFrame end = pause != null ? new PetFrame(Pose.Pause,pause,step,total) :
            failed ? new PetFrame(Pose.Error,"未完成",step,total) : new PetFrame(Pose.Done,"完成",total,total);
        tracking = false;
        actions = null;
        pause = null;
        PetWindow.Publish(end,true);
    }
}
