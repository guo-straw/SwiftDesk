using System;
using System.Threading;
using System.Windows.Automation;

internal sealed class ChangeSignal : IDisposable
{
    const int FallbackMs = 250;
    readonly AutoResetEvent signal = new AutoResetEvent(false);
    readonly object gate = new object();
    AutomationElement root;
    bool properties, structure, disposed;

    internal void Listen(AutomationElement window)
    {
        root = window;
        Automation.AddStructureChangedEventHandler(window, TreeScope.Subtree, Changed);
        structure = true;
        Automation.AddAutomationPropertyChangedEventHandler(window, TreeScope.Subtree, Changed,
            AutomationElement.NameProperty, AutomationElement.AutomationIdProperty,
            AutomationElement.IsEnabledProperty, AutomationElement.IsOffscreenProperty);
        properties = true;
    }

    void Changed(object sender, EventArgs args)
    {
        lock (gate) if (!disposed) signal.Set();
    }

    internal void Wait(CancellationToken token, int left)
    {
        // 部分自绘控件不发出变化通知，保留低频复查。
        WaitHandle.WaitAny(new WaitHandle[] { signal, token.WaitHandle }, Math.Min(left, FallbackMs));
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            signal.Dispose();
        }
        try
        {
            if (properties) Automation.RemoveAutomationPropertyChangedEventHandler(root, Changed);
        }
        finally
        {
            if (structure) Automation.RemoveStructureChangedEventHandler(root, Changed);
        }
    }
}
