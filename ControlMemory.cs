using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;

internal static class ControlMemory
{
    const int MaxSelectors = 64;
    static readonly Dictionary<Tuple<string,string>,Condition> selectors = new Dictionary<Tuple<string,string>,Condition>();
    static string revision;
    static string scope;
    static string[] hashes;
    static int hits;

    internal static int Hits { get { return hits; } }

    // 服务串行处理请求。只缓存查询条件，输入前仍然检查当前控件是否唯一可用。
    internal static Condition Match(string name, string id)
    {
        Condition filter;
        if (!selectors.TryGetValue(Tuple.Create(name,id), out filter)) return null;
        hits++;
        return filter;
    }

    internal static void Remember(string name, string id, Condition filter)
    {
        if (selectors.Count == MaxSelectors) selectors.Clear();
        selectors[Tuple.Create(name,id)] = filter;
    }

    internal static object SnapshotFor(Request request, List<object> controls, List<object> completed, Native.Rect area, bool truncated, Stopwatch clock, bool refreshed)
    {
        string window = request.Pid + ":" + request.Handle.ToInt64();
        string key = Server.Encode(new {window, request.Filter, request.Limit});
        bool delta = revision != null && request.Since == revision && scope == key;
        List<object> changed = new List<object>();
        string[] current = new string[controls.Count];
        using (SHA256 sha = SHA256.Create())
        {
            for (int i=0; i<controls.Count; i++)
            {
                current[i] = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(Server.Encode(controls[i]))));
                if (delta && (i >= hashes.Length || hashes[i] != current[i]))
                    changed.Add(new {index=i, control=controls[i]});
            }
        }
        hashes = current;
        scope = key;
        revision = Guid.NewGuid().ToString("N");
        bool foreground = Native.GetForegroundWindow() == request.Handle;
        if (delta) return Server.Result(new {window, title=request.ExpectedTitle, width=area.Width, height=area.Height, foreground,
            revision, refreshed, delta, count=controls.Count, changed, truncated, elapsedMs=clock.ElapsedMilliseconds},false,null);
        return Server.Result(new {completed, window, title=request.ExpectedTitle, width=area.Width, height=area.Height,
            foreground, revision, refreshed, delta, controls, truncated, elapsedMs=clock.ElapsedMilliseconds},false,null);
    }
}
