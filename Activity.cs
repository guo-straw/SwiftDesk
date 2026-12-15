using System;
using System.Diagnostics;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static class Activity
{
    const int Capacity = 128;
    static readonly Queue<double> recent = new Queue<double>();
    static readonly Process self = Process.GetCurrentProcess();
    static readonly TimeSpan initial = self.TotalProcessorTime;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static readonly Dictionary<string,int> counts = new Dictionary<string,int>();
    static int calls, errors;

    internal static object Execute(Request request, Func<object> action)
    {
        if (request.Tool == Tool.metrics) return Summary();
        string name = request.Route == null ? request.Tool.ToString() : "flow."+request.Route;
        int n;
        counts.TryGetValue(name,out n);
        counts[name]=n+1;
        calls++;
        Stopwatch timer = Stopwatch.StartNew();
        bool failed = true;
        try
        {
            Map response = (Map)action();
            failed = (bool)response["isError"];
            return response;
        }
        finally
        {
            if (failed) errors++;
            if (recent.Count == Capacity) recent.Dequeue();
            recent.Enqueue(timer.Elapsed.TotalMilliseconds);
        }
    }

    static double? Percentile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return null;
        return Math.Round(sorted[(int)Math.Ceiling(q*sorted.Length)-1],3);
    }

    static object Summary()
    {
        self.Refresh();
        double[] sorted=recent.ToArray();
        Array.Sort(sorted);
        double cpu=(self.TotalProcessorTime-initial).TotalMilliseconds;
        double ms=clock.Elapsed.TotalMilliseconds;
        return Server.Result(new {
            calls, errors, counts, samples=sorted.Length, p50Ms=Percentile(sorted,.5), p95Ms=Percentile(sorted,.95),
            intervalMs=Math.Round(ms), cpuMs=Math.Round(cpu,2),
            cpuPercent=Math.Round(100*cpu/(Math.Max(ms,1)*Environment.ProcessorCount),3),
            workingSetMiB=Math.Round(self.WorkingSet64/1048576.0,2),
            privateMiB=Math.Round(self.PrivateMemorySize64/1048576.0,2),
            selectorHits=ControlMemory.Hits
        },false,null);
    }
}
