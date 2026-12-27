using System.Security.Cryptography;
using System.Text.Json;

namespace ProtonCompanion;

internal record SplitPlan(string SourceId,string NewName,int[] Selected,string RemainingDraft,string ExtractedDraft,int BranchCount);
internal record SplitBackup(string AccountRoute,FilterEntry[] Original,SplitPlan Plan,DateTimeOffset Created);

internal static partial class SieveMerge {
    // A top-level OR is separable. An AND, NOT, or another nested unit stays intact.
    internal static string[] Branches(SieveRule rule){
        var result=new List<string>();
        void Walk(string condition){
            var tokens=Lex(condition);var c=new Cursor(tokens);
            if(c.Accept("anyof")){
                c.Need("(");
                do{int start=c.I;c.Test();Walk(Canon(c.Range(start)));}while(c.Accept(","));
                c.Need(")");if(!c.End)throw new FormatException("Unexpected extra OR syntax");return;
            }
            c.Test();if(!c.End)throw new FormatException("Unexpected condition suffix");
            // Sieve address/header/envelope tests match ANY key in the final key list.
            // Do not split exists (all listed headers must exist), allof, or negations.
            if(tokens.Count>0&&new[]{"address","header","envelope"}.Contains(tokens[0],StringComparer.OrdinalIgnoreCase)&&tokens[^1]=="]"){
                int start=tokens.FindLastIndex(t=>t=="[");
                if(start>0){
                    var values=tokens.Skip(start+1).Take(tokens.Count-start-2).ToArray();
                    if(values.Length>=3&&values.Length%2==1&&values.Where((_,i)=>i%2==0).All(IsString)&&values.Where((_,i)=>i%2==1).All(x=>x==",")){
                        foreach(var value in values.Where((_,i)=>i%2==0))result.Add(Canon(tokens.Take(start).Append(value)));
                        return;
                    }
                }
            }
            result.Add(Canon(tokens));
        }
        Walk(rule.Condition);return result.ToArray();
    }
    internal static string DraftBranches(SieveRule rule,IEnumerable<string> conditions,IEnumerable<string>? required=null){
        var list=conditions.Distinct(StringComparer.Ordinal).ToArray();
        if(list.Length==0)throw new InvalidOperationException("No condition selected.");
        var req=(required??rule.Requires).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        var pre=req.Length>0?"require ["+string.Join(", ",req.Select(x=>"\""+x+"\""))+"];\n\n":"";
        var test=list.Length==1?list[0]:"anyof (\n    "+string.Join(",\n    ",list)+"\n)";
        return pre+(rule.Guard.Length>0?rule.Guard+"\n\n":"")+"if "+test+" {\n"+rule.Actions+"\n}\n";
    }
    public static MergeCandidate? SelectTarget(IEnumerable<FilterEntry> input,string targetId,IEnumerable<string> ids,out string reason,bool normalize=false){
        reason="";var all=input.OrderBy(x=>x.Order).ToArray();var wanted=ids.Append(targetId).ToHashSet();
        var selected=all.Where(x=>wanted.Contains(x.Id)).ToArray();
        var target=selected.SingleOrDefault(x=>x.Id==targetId);
        if(target==null||selected.Length!=wanted.Count||selected.Length<2){reason="Choose an existing target and at least one other filter.";return null;}
        if(selected.Any(x=>!x.Enabled)){reason="Only enabled rules may be combined.";return null;}
        if(all.Any(x=>x.Id!=targetId&&x.Name.Trim().Equals(target.Name.Trim(),StringComparison.OrdinalIgnoreCase))){reason="The target name is not unique.";return null;}
        var parsed=new List<SieveRule>();
        foreach(var f in selected){var r=Parse(f,out var why);if(r==null){reason=$"{f.Name}: {why}.";return null;}parsed.Add(r);}
        var anchor=parsed.Single(x=>x.Entry.Id==targetId);
        var changes=parsed.Where(x=>x.ActionKey!=anchor.ActionKey||x.Guard!=anchor.Guard).Select(x=>$"#{x.Entry.Order} {x.Entry.Name} ({(x.ActionKey!=anchor.ActionKey?"different actions":"same actions")}; {(x.Guard!=anchor.Guard?"different spam handling":"same spam handling")})").ToArray();
        if(changes.Length>0&&!normalize){reason="Actions or spam handling differ. Select the explicit target-behavior option only if you intend to change their behavior.";return null;}
        var crossing=all.Where(x=>x.Order>selected[0].Order&&x.Order<selected[^1].Order&&!wanted.Contains(x.Id)&&x.Enabled)
            .Where(x=>{var r=Parse(x,out _);return r==null||r.ActionKey!=anchor.ActionKey||r.Guard!=anchor.Guard;}).Select(x=>$"#{x.Order} {x.Name}").ToArray();
        var members=new[]{target}.Concat(selected.Where(x=>x.Id!=targetId)).ToArray();
        var requirements=anchor.Requires.Concat(parsed.SelectMany(x=>x.Requires).Where(x=>!GuardExtensions.Contains(x)));
        var draft=DraftBranches(anchor,new[]{anchor}.Concat(parsed.Where(x=>x.Entry.Id!=targetId)).SelectMany(Branches),requirements);
        if(Parse(target with{Sieve=draft},out var draftWhy)==null){reason="Generated draft is outside the supported subset: "+draftWhy;return null;}
        return new(target.Name,members,draft,true,true,crossing.Length>0,crossing,targetId,changes.Length>0,changes);
    }
    internal static SplitPlan? PlanSplit(FilterEntry[] all,string id,IEnumerable<int> indices,string newName,out string reason){
        reason="";var source=all.SingleOrDefault(x=>x.Id==id);
        if(source==null){reason="Source filter no longer exists.";return null;}
        var rule=Parse(source,out reason);if(rule==null)return null;
        var branches=Branches(rule);var picked=indices.Distinct().Order().ToArray();newName=newName.Trim();
        if(picked.Length<1||picked.Length>=branches.Length||picked.Any(x=>x<0||x>=branches.Length)){reason="Select at least one, but not all, independent conditions.";return null;}
        if(newName.Length==0||newName.Length>100||newName.Any(char.IsControl)||all.Any(x=>x.Name.Trim().Equals(newName,StringComparison.OrdinalIgnoreCase))){reason="Enter a unique new filter name (1–100 characters).";return null;}
        return new(id,newName,picked,DraftBranches(rule,branches.Where((_,i)=>!picked.Contains(i))),DraftBranches(rule,picked.Select(i=>branches[i])),branches.Length);
    }
    public static void BranchTests(){
        int n=0;void C(bool b,string label){if(!b)throw new Exception(label);n++;}
        var a=new FilterEntry("a","Combined",true,1,"require \"fileinto\"; if anyof(address :is \"from\" [\"a@example.test\",\"b@example.test\"],anyof(header :contains \"subject\" \"news\",allof(header :is \"X-Test\" \"x\",not exists [\"X-A\",\"X-B\"]))) {fileinto \"News\";}");
        var r=Parse(a,out var why)??throw new Exception(why);var parts=Branches(r);
        C(parts.Length==4,"flatten nested OR and key list");C(parts[^1].StartsWith("allof")&&parts[^1].Contains("not exists"),"AND and NOT retained");
        C(Branches(Parse(a with{Sieve="require \"fileinto\"; if exists [\"A\",\"B\"] {fileinto \"News\";}"},out _)!).Length==1,"exists list not split");
        var p=PlanSplit([a],"a",[1,3],"Extracted",out why)??throw new Exception(why);
        var rem=Parse(a with{Sieve=p.RemainingDraft},out _)!.Condition;var ext=Parse(a with{Sieve=p.ExtractedDraft},out _)!.Condition;
        C(rem.Contains("a@example.test")&&!rem.Contains("b@example.test")&&ext.Contains("b@example.test")&&ext.Contains("allof"),"partitions selected branches");
        C(PlanSplit([a],"a",[0,1,2,3],"All",out _)==null,"all blocked");C(PlanSplit([a],"a",[0],"Combined",out _)==null,"duplicate name");
        var b=new FilterEntry("b","Earlier",true,1,"require \"fileinto\"; if address :is \"from\" \"c@example.test\" {fileinto \"News\";}");
        var inter=new FilterEntry("inter","Middle",true,2,"require \"fileinto\"; if true {fileinto \"Other\";}");
        var target=a with{Order=3};var m=SelectTarget([b,inter,target],"a",["b"],out why)??throw new Exception(why);
        C(m.Members[0].Id=="a"&&m.Name=="Combined"&&m.PriorityRisk,"target preserved with priority warning");C(Branches(Parse(a with{Sieve=m.Draft},out _)!).Length==5,"flat combined branches");
        MergeSafety.Validate(new("https://account.proton.me/u/0/mail/filters",[b,inter,target],m,DateTimeOffset.UtcNow));
        C(SelectTarget([b,target with{Enabled=false}],"a",["b"],out _)==null,"disabled target rejected");
        C(SelectTarget([b,inter,target],"a",["inter"],out _)==null,"different actions rejected");
        var normalized=SelectTarget([b,inter,target],"a",["inter"],out _,true);
        C(normalized is{NormalizeToTarget:true}&&normalized.ActionChangeNames!.Length==1&&normalized.Draft.Contains("fileinto \"News\"")&&!normalized.Draft.Contains("fileinto \"Other\""),"explicit normalization only");
        MergeSafety.Validate(new("https://account.proton.me/u/0/mail/filters",[b,inter,target],normalized!,DateTimeOffset.UtcNow));
        var guardReq="require [\"include\",\"environment\",\"variables\",\"relational\",\"comparator-i;ascii-numeric\",\"spamtest\",\"fileinto\"];\n";
        var guarded=b with{Sieve=guardReq+ProtonSpamGuard+"\nif true {fileinto \"News\";}"};
        var plain=SelectTarget([guarded,target],"a",["b"],out _,true);
        C(plain?.NormalizeToTarget==true&&Parse(target with{Sieve=plain.Draft},out _)?.Guard=="","explicit normalization removes source-only guard");
        var guardedTarget=SelectTarget([guarded,target],"b",["a"],out _,true);
        C(guardedTarget?.NormalizeToTarget==true&&Parse(guarded with{Sieve=guardedTarget.Draft},out _)?.Guard==ProtonSpamGuard,"explicit normalization retains target guard");
        Console.WriteLine($"{n} branch and target-merge checks passed.");
    }
}

internal static class SplitSafety {
    public static string DirectoryPath=>MergeSafety.DirectoryPath;
    public static void Validate(SplitBackup b){
        if(!MailRules.IsSettings(new Uri(b.AccountRoute),"filters")||b.Original.Any(x=>x.Sieve==null)||b.Original.Select(x=>x.Id).Distinct().Count()!=b.Original.Length)throw new InvalidOperationException("Invalid split backup.");
        var p=SieveMerge.PlanSplit(b.Original,b.Plan.SourceId,b.Plan.Selected,b.Plan.NewName,out var why);
        if(p==null||p.RemainingDraft!=b.Plan.RemainingDraft||p.ExtractedDraft!=b.Plan.ExtractedDraft||p.BranchCount!=b.Plan.BranchCount)throw new InvalidOperationException("Split no longer matches its original definition: "+why);
    }
    public static string Save(SplitBackup b){
        Validate(b);Directory.CreateDirectory(DirectoryPath);
        var path=Path.Combine(DirectoryPath,$"split-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.pcsplit");
        var encrypted=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(b),null,DataProtectionScope.CurrentUser);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);stream.Write(encrypted);stream.Flush(true);return path;
    }
    public static SplitBackup Load(string path){
        var b=JsonSerializer.Deserialize<SplitBackup>(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser))??throw new InvalidOperationException("Invalid split recovery file.");
        Validate(b);return b;
    }
    // Exact same unrelated definitions/order, allowing only the one split placeholder/new rule.
    public static bool TryRecover(SplitBackup b,FilterEntry[] actual,out FilterEntry? extra,out string reason){
        extra=null;reason="";
        var newRows=actual.Where(x=>b.Original.All(y=>y.Id!=x.Id)).ToArray();
        if(newRows.Length>1){reason="Unexpected new rules; restore stopped.";return false;}
        if(newRows.Length==1){
            extra=newRows[0];
            if(extra.Name!=b.Plan.NewName||!(MergeSafety.Norm(extra.Sieve)==MergeSafety.Norm(CleanupSafety.Placeholder)||MergeSafety.Norm(extra.Sieve)==MergeSafety.Norm(b.Plan.ExtractedDraft))){reason="Extracted rule changed; restore stopped.";return false;}
        }
        var kept=CleanupSafety.Renumber(actual.Where(x=>b.Original.Any(y=>y.Id==x.Id)));
        if(kept.Length!=b.Original.Length){reason="A previous rule is missing.";return false;}
        var reduced=b.Original.Select(x=>x.Id==b.Plan.SourceId?x with{Sieve=b.Plan.RemainingDraft}:x).ToArray();
        if(!MergeSafety.SameList(kept,b.Original)&&!MergeSafety.SameList(kept,reduced)){reason="An original rule or its relative order changed.";return false;}
        return true;
    }
    public static void Tests(){
        var a=new FilterEntry("a","Combined",true,1,"require \"fileinto\"; if anyof(true,false) {fileinto \"News\";}");
        var other=new FilterEntry("b","Other",true,2,"keep;");
        var orig=new[]{a,other};
        var plan=SieveMerge.PlanSplit(orig,"a",[1],"Extracted",out _)??throw new Exception("split fixture");
        var b=new SplitBackup("https://account.proton.me/u/0/mail/filters",orig,plan,DateTimeOffset.UtcNow);Validate(b);
        int n=0;void C(bool v){if(!v)throw new Exception("Split safety test "+n);n++;}
        C(TryRecover(b,orig,out _,out _));
        var extra=new FilterEntry("new","Extracted",false,2,CleanupSafety.Placeholder);
        C(TryRecover(b,[a,extra,other with{Order=3}],out var x,out _)&&x==extra);
        C(TryRecover(b,[a with{Sieve=plan.RemainingDraft},extra with{Sieve=plan.ExtractedDraft,Enabled=true},other with{Order=3}],out _,out _));
        C(!TryRecover(b,[a,extra,other with{Order=3,Sieve="discard;"}],out _,out _));
        C(!TryRecover(b,[a,extra with{Sieve="discard;"},other with{Order=3}],out _,out _));
        C(!TryRecover(b,[other with{Order=1},a with{Order=2}],out _,out _));
        var cipher=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(b),null,DataProtectionScope.CurrentUser);
        Validate(JsonSerializer.Deserialize<SplitBackup>(ProtectedData.Unprotect(cipher,null,DataProtectionScope.CurrentUser))!);
        Console.WriteLine($"{n} split transaction checks passed.");
    }
}
