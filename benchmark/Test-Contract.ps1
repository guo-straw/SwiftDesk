$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
foreach($script in (Get-ChildItem $root -Filter *.ps1 -Recurse)){
    $issues=$null
    [void][Management.Automation.Language.Parser]::ParseFile($script.FullName,[ref]$null,[ref]$issues)
    if($issues){throw $issues[0]}
}
$source=Get-Content -LiteralPath "$root\Contract.cs" -Raw -Encoding utf8
$source+=@'
internal sealed class UserMessage : Exception {internal UserMessage(string s):base(s){}}
internal static class Browser {internal static bool Shared(Map data){throw new NotSupportedException();}}
internal static class Input {internal static ushort[] ParseKeys(string s){throw new NotSupportedException();}}
public static class OfflineContract {
    static void Check(bool ok){if(!ok)throw new Exception("unexpected routing or options");}
    static Request Parse(Map data){return Contract.Parse(new Map{{"name","windows"},{"arguments",data}});}
    static void Reject(Map data){
        try {Parse(data);} catch(UserMessage){return;}
        throw new Exception("invalid request accepted");
    }
    public static void Run(){
        Request plain=Parse(new Map());
        Check(plain.Target==Workspace.main && plain.After==Snapshot.none);
        Request opt=Parse(new Map{{"filter","Title"},{"inspect",true},{"controlFilter","Save"},{"limit",12}});
        Check(opt.Target==Workspace.main && opt.Filter=="Title" && opt.ControlFilter=="Save" && opt.Limit==12 && opt.After==Snapshot.controls);
        Check(Parse(new Map{{"filter","A"},{"inspect",true}}).Limit==40);
        Check(Parse(new Map{{"desktop","child"}}).Target==Workspace.child);
        Check(Parse(new Map{{"browser","chrome"},{"filter","A"}}).Browser==Engine.chrome);
        Reject(new Map{{"inspect",true}});
        Reject(new Map{{"inspect",true},{"filter","  "}});
        Reject(new Map{{"controlFilter","Save"}});
        Reject(new Map{{"filter","Title"},{"inspect",true},{"limit",101}});
        Reject(new Map{{"desktop","auto"}});
        Reject(new Map{{"filter","Title"},{"inspect",true},{"steps",new object[0]}});
        Map steps = new Map{{"op","wait"},{"name","Ready"}};
        Map target = new Map{{"expectedTitle","Example"},{"steps",new object[]{steps}}};
        Map batch = new Map{{"name","flow"},{"arguments",target}};
        Request plan = Contract.Parse(batch);
        Check(plan.Target==Workspace.main && plan.Route=="desktop" && plan.Tool==Tool.run);
        foreach(string invalid in new string[]{"origin","desktop","window","command"}){
            Map mixed = new Map(target){{invalid,"other"}};
            try {Contract.Parse(new Map{{"name","flow"},{"arguments",mixed}});}
            catch(UserMessage){continue;}
            throw new Exception("mixed flow accepted");
        }
        Check(Contract.Parse(new Map{{"name","metrics"}}).Tool==Tool.metrics);
        Console.WriteLine("17 offline contract checks passed");
    }
}
'@
Add-Type -TypeDefinition $source -CompilerOptions '/nowarn:0649'
[OfflineContract]::Run()
