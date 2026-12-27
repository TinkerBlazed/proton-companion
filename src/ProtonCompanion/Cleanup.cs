using System.Text.Json;
using System.Windows.Forms;

namespace ProtonCompanion;

internal static class CleanupSafety {
    // A temporary, enabled-on-creation rule must never execute an action.
    public const string Placeholder="if false { stop; }\n";
    public static FilterEntry[] Renumber(IEnumerable<FilterEntry> rows)=>rows.Select((x,i)=>x with{Order=i+1}).ToArray();
    public static bool IsCleanupState(MergeBackup b,FilterEntry[] actual){
        var target=MergeSafety.Target(b);
        var removable=b.Candidate.Members.Skip(1).Select(x=>x.Id).ToHashSet();
        var ids=actual.Select(x=>x.Id).ToHashSet();
        return target.Where(x=>!ids.Contains(x.Id)).All(x=>removable.Contains(x.Id))&&
            MergeSafety.SameList(Renumber(target.Where(x=>ids.Contains(x.Id))),actual);
    }
    // Preserve unrelated order changes, but never silently move the combined range or accept unrelated content/state changes.
    public static MergeBackup? RebaseOrder(MergeBackup b,FilterEntry[] actual){
        if(IsCleanupState(b,actual))return b;
        var members=b.Candidate.Members.Select(x=>x.Id).ToHashSet();
        var anchor=b.Candidate.Members[0];var target=MergeSafety.Target(b);
        var present=actual.Where(x=>members.Contains(x.Id)).ToArray();
        if(present.Length==0||present[0].Id!=anchor.Id||present[0].Order!=anchor.Order||!present.Select(x=>x.Order).SequenceEqual(Enumerable.Range(anchor.Order,present.Length)))return null;
        if(!present.Select(x=>x.Id).SequenceEqual(b.Candidate.Members.Where(x=>present.Any(y=>y.Id==x.Id)).Select(x=>x.Id)))return null;
        if(actual.Any(x=>!target.Any(y=>y.Id==x.Id&&MergeSafety.Same(x,y with{Order=x.Order}))))return null;
        var unrelated=b.Original.Where(x=>!members.Contains(x.Id)).ToArray();
        if(unrelated.Any(x=>actual.All(y=>y.Id!=x.Id)))return null;
        // Priority relative to the combined group must not change.
        if(!unrelated.Where(x=>x.Order<anchor.Order).Select(x=>x.Id).ToHashSet().SetEquals(actual.Where(x=>x.Order<anchor.Order).Select(x=>x.Id)))return null;
        var restored=Renumber(actual.Take(anchor.Order-1).Concat(b.Candidate.Members).Concat(actual.Skip(anchor.Order-1+present.Length)));
        var candidate=b.Candidate with{Members=restored.Where(x=>members.Contains(x.Id)).ToArray()};
        var rebased=new MergeBackup(b.AccountRoute,restored,candidate,DateTimeOffset.UtcNow);
        try{MergeSafety.Validate(rebased);}catch(InvalidOperationException){return null;}
        return IsCleanupState(rebased,actual)?rebased:null;
    }
    public static Dictionary<string,FilterEntry> RecoveryMap(MergeBackup b,FilterEntry[] actual){
        var members=b.Candidate.Members.Skip(1).Select(x=>x.Id).ToHashSet();
        if(b.Original.Select(x=>x.Name.Trim().ToLowerInvariant()).Distinct().Count()!=b.Original.Length)throw new InvalidOperationException("Original rule names are not unique.");
        var anchor=b.Candidate.Members[0];var merged=MergeSafety.Target(b)[anchor.Order-1];
        Dictionary<string,FilterEntry> map=[];
        foreach(var f in actual){
            var orig=b.Original.SingleOrDefault(x=>x.Id==f.Id);
            if(orig==null){
                orig=b.Original.SingleOrDefault(x=>members.Contains(x.Id)&&x.Name==f.Name);
                if(orig==null)throw new InvalidOperationException("Unexpected filter; recovery stopped.");
            }
            bool equal=MergeSafety.Same(f,orig with{Id=f.Id,Order=f.Order},true);
            if(orig.Id==anchor.Id){
                if(f.Id!=orig.Id||!equal&&!MergeSafety.Same(f,merged with{Order=f.Order}))throw new InvalidOperationException("Combined rule has changed.");
            }else if(members.Contains(orig.Id)){
                if(f.Name!=orig.Name||!(MergeSafety.Norm(f.Sieve)==MergeSafety.Norm(orig.Sieve)||f.Id!=orig.Id&&MergeSafety.Norm(f.Sieve)==MergeSafety.Norm(Placeholder)))throw new InvalidOperationException("Original or replacement rule has changed.");
            }else if(f.Id!=orig.Id||!equal)throw new InvalidOperationException("An unrelated rule has changed.");
            if(!map.TryAdd(orig.Id,f))throw new InvalidOperationException("Ambiguous recovered rule.");
        }
        if(b.Original.Any(x=>!members.Contains(x.Id)&&!map.ContainsKey(x.Id)))throw new InvalidOperationException("A required original or unrelated rule is missing.");
        var preserved=b.Original.Where(x=>!members.Contains(x.Id)||map.TryGetValue(x.Id,out var f)&&f.Id==x.Id).Select(x=>x.Id).ToArray();
        var preservedSet=preserved.ToHashSet();
        if(!actual.Where(x=>preservedSet.Contains(x.Id)).Select(x=>x.Id).SequenceEqual(preserved))throw new InvalidOperationException("Existing rules have been reordered outside the recovery plan.");
        if(map[anchor.Id].Name==anchor.Name&&MergeSafety.Norm(map[anchor.Id].Sieve)==MergeSafety.Norm(anchor.Sieve)&&members.Any(x=>!map.ContainsKey(x)))throw new InvalidOperationException("Required combined coverage is missing; manual review needed.");
        return map;
    }
    public static bool Restored(MergeBackup b,FilterEntry[] actual){
        var map=RecoveryMap(b,actual);
        return actual.Length==b.Original.Length&&b.Original.All(x=>map.TryGetValue(x.Id,out var row)&&MergeSafety.Same(row,x with{Id=row.Id}));
    }
    public static void Tests(){
        int count=0;void Check(bool b){if(!b)throw new Exception("Cleanup check "+count);count++;}
        var a=new FilterEntry("a","News: A",true,1,"require \"fileinto\"; if true {fileinto \"News\";}");
        var c=new FilterEntry("b","News: B",true,2,"require \"fileinto\"; if false {fileinto \"News\";}");
        var other=new FilterEntry("other","Other",true,3,"keep;");
        var all=new[]{a,c,other};var b=new MergeBackup("https://account.proton.me/u/0/mail/filters",all,SieveMerge.Review(all).Candidates.Single(),DateTimeOffset.UtcNow);
        var target=MergeSafety.Target(b);var deleted=Renumber(target.Where(x=>x.Id!="b"));
        Check(IsCleanupState(b,target));Check(IsCleanupState(b,deleted));Check(!IsCleanupState(b,MergeSafety.Target(b,false)));Check(!IsCleanupState(b,Renumber(target.Where(x=>x.Id!="other"))));
        Check(RecoveryMap(b,deleted).Count==2); var fourth=new FilterEntry("other2","Other 2",true,4,"keep;");var larger=b with{Original=[a,c,other,fourth]};var changed=Renumber(new[]{MergeSafety.Target(larger)[0],MergeSafety.Target(larger)[1],fourth,other});var rb=RebaseOrder(larger,changed);Check(rb!=null&&IsCleanupState(rb,changed));Check(RebaseOrder(larger,Renumber(new[]{fourth,changed[0],changed[1],other}))==null);
        var replacement=Renumber(deleted.Append(c with{Id="new",Sieve=Placeholder,Enabled=false}));
        Check(RecoveryMap(b,replacement)["b"].Id=="new");
        Check(!Restored(b,replacement));Check(Restored(b,[a,c with{Id="new"},other]));
        Check(!Restored(b,[a,other with{Order=2},c with{Id="new",Order=3}]));
        bool refused=false;try{RecoveryMap(b,[deleted[0],deleted[1] with{Sieve="discard;"}]);}catch(InvalidOperationException){refused=true;}Check(refused);
        Console.WriteLine($"{count} cleanup and recreated-rule recovery checks passed.");
    }
}

internal static class CleanupScripts {
    public static string DeleteMenu(FilterEntry f)=>"""
(()=>{
 const q=__Q__,t=[...document.querySelectorAll('table')].filter(x=>x.querySelector('caption')?.textContent.trim()==='Filters');
 if(t.length!==1||document.querySelector('[role=dialog]'))return {ok:false,error:'Unexpected settings state'};
 const row=[...t[0].querySelectorAll('tbody tr')].filter(x=>x.getClientRects().length)[q.order-1],n=row?.cells[1]?.querySelector('div[title]'),toggle=row?.cells[1]?.querySelector('input[type=checkbox][id^="item-"]');
 if(n?.title!==q.name||toggle?.id!==q.id||toggle.checked)return {ok:false,error:'Disabled original not verified'};
 const bs=[...row.cells[2].querySelectorAll('button')].filter(b=>b.getClientRects().length&&!b.disabled&&[b.getAttribute('aria-label'),b.title,b.getAttribute('aria-description')].includes('Open actions dropdown'));
 if(bs.length!==1)return {ok:false,error:'No unique actions dropdown'};bs[0].click();return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(new{id=f.Id,name=f.Name,order=f.Order}));
    public static string OpenDelete(FilterEntry f)=>"""
(()=>{
 const q=__Q__,norm=s=>(s||'').replace(/[\u201c\u201d]/g,'"');
 const b=[...document.querySelectorAll('button,[role=menuitem]')].filter(b=>b.getClientRects().length&&!b.closest('tr')&&!b.disabled&&norm(b.getAttribute('aria-label')||b.title)==='Delete filter "'+q+'"');
 if(b.length!==1)return {ok:false,error:'Exact Delete action unavailable'};b[0].click();return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(f.Name));
    public static string ConfirmDelete(FilterEntry f,bool commit=true)=>"""
(()=>{
 const q=__Q__,ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(d=>d.getClientRects().length&&d.innerText.includes('Delete filter?')&&[...d.querySelectorAll('strong[title]')].some(n=>n.title===q.name&&n.textContent.trim()===q.name));
 const b=[...new Set(ds.flatMap(d=>[...d.querySelectorAll('button')]))].filter(x=>!x.disabled&&x.getClientRects().length&&x.textContent.trim()==='Delete');
 if(b.length!==1)return {ok:false,error:'Exact Proton confirmation not found; nothing deleted'};if(q.commit)b[0].click();return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(new{name=f.Name,commit}));
    public const string OpenAdd="""
(()=>{
 const b=[...document.querySelectorAll('button')].filter(x=>x.getClientRects().length&&!x.disabled&&x.textContent.trim().toLowerCase()==='add sieve filter');
 if(b.length!==1||document.querySelector('[role=dialog]'))return {ok:false,error:'Add Sieve filter unavailable'};b[0].click();return {ok:true};
})()
""";
    public static string NameNew(string name)=>"""
(()=>{
 const q=__Q__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]');
 if(!d?.innerText.includes('Add Sieve filter')||!n||n.value!=='')return {ok:false,error:'Unexpected new-rule editor'};
 Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(n,q);n.dispatchEvent(new Event('input',{bubbles:true}));return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(name));
    public static string CodeNew(string name,string? draft=null)=>"""
(()=>{
 const q=__Q__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]'),cm=d?.querySelector('.CodeMirror')?.CodeMirror;
 if(!d?.innerText.includes('Add Sieve filter')||n?.value!==q.name||!cm)return {ok:false,error:'Unexpected new-rule editor'};
 cm.replaceRange(q.code,{line:0,ch:0},{line:cm.lastLine(),ch:cm.getLine(cm.lastLine()).length},'+input');return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(new{name,code=draft??CleanupSafety.Placeholder}));
    public static string SaveNew(string name,bool commit=true,string? draft=null)=>"""
(()=>{
 const q=__Q__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]'),cm=d?.querySelector('.CodeMirror')?.CodeMirror;
 if(!d?.innerText.includes('Add Sieve filter')||n?.value!==q.name||cm?.getValue().replace(/\r\n/g,'\n').trimEnd()!==q.code.trimEnd())return {ok:false,error:'No-action recovery draft did not match; nothing created'};
 const b=[...d.querySelectorAll('button[type=submit]')].filter(x=>!x.disabled&&x.getClientRects().length&&x.textContent.trim()==='Save');
 if(b.length!==1)return {ok:false,error:'Proton Save unavailable'};if(q.commit)b[0].click();return {ok:true};
})()
""".Replace("__Q__",JsonSerializer.Serialize(new{name,code=draft??CleanupSafety.Placeholder,commit}));
    public static string DragPoints(FilterEntry from,FilterEntry to)=>"""
(()=>{
 const q=__Q__,table=[...document.querySelectorAll('table')].filter(x=>x.querySelector('caption')?.textContent.trim()==='Filters');
 if(table.length!==1||document.querySelector('[role=dialog]'))return {ok:false,error:'Unexpected settings state'};
 const rows=[...table[0].querySelectorAll('tbody tr')].filter(x=>x.getClientRects().length);
 const source=rows[q.fromOrder-1],target=rows[q.toOrder-1];
 const id=r=>r?.cells[1]?.querySelector('input[type=checkbox][id^="item-"]')?.id;
 if(id(source)!==q.fromId||id(target)!==q.toId)return {ok:false,error:'Rows changed'};
 const sh=source.querySelector('[data-testid="table:order-icon"]'),th=target.querySelector('[data-testid="table:order-icon"]');
 if(!sh||!th)return {ok:false,error:'Reorder handle unavailable'};
 source.scrollIntoView({block:'center',inline:'nearest'});const a=sh.getBoundingClientRect(),b=th.getBoundingClientRect(),x=a.left+a.width/2,y=a.top+a.height/2,ty=b.top+b.height/2;
 if(x<0||x>innerWidth||y<0||y>innerHeight||ty<0||ty>innerHeight)return {ok:false,error:'Reorder handles not both visible'};
 return {ok:true,value:JSON.stringify({x,y,ty})};
})()
""".Replace("__Q__",JsonSerializer.Serialize(new{fromId=from.Id,toId=to.Id,fromOrder=from.Order,toOrder=to.Order}));
}

internal sealed partial class MainForm {
    readonly Button cleanupMerge=new(){Text="Delete merged originals...",AutoSize=true,MinimumSize=new(190,36)};
    async Task<FilterEntry[]> DeleteOriginals(MergeBackup b,FilterEntry[] actual){
        if(!CleanupSafety.IsCleanupState(b,actual))throw new InvalidOperationException("The combined rule or surrounding rules differ from the completed merge. No deletion permitted.");
        foreach(var old in b.Candidate.Members.Skip(1).Reverse()){
            var f=actual.SingleOrDefault(x=>x.Id==old.Id);if(f==null)continue;
            if(f.Enabled||!MergeSafety.SameList(await Metadata(),actual,false))throw new InvalidOperationException("Rule state changed; cleanup stopped.");
            Say("Deleting a verified disabled merged original...");
            await Act(CleanupScripts.DeleteMenu(f));var menu=await WaitFor(CleanupScripts.OpenDelete(f));
            if(!menu.Ok)throw new InvalidOperationException(menu.Error);
            var confirm=await WaitFor(CleanupScripts.ConfirmDelete(f));
            if(!confirm.Ok)throw new InvalidOperationException(confirm.Error);
            actual=CleanupSafety.Renumber(actual.Where(x=>x.Id!=f.Id));await WaitMeta(actual);
        }
        var verified=await Fresh(b.AccountRoute);
        if(!MergeSafety.SameList(actual,verified)||!CleanupSafety.IsCleanupState(b,verified))throw new InvalidOperationException("Cleanup did not verify. Recovery file remains available.");
        return verified;
    }
    void ShowRecoveryOrder(MergeBackup b){
        var f=new Form{Text="Recovery order checklist",Width=470,Height=530,StartPosition=FormStartPosition.CenterParent};
        f.Controls.Add(new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Text="Use Proton connection to position the disabled recreated rules exactly as listed; then choose Restore from backup again. Keep the combined rule enabled until restoration finishes."+Environment.NewLine+Environment.NewLine+string.Join(Environment.NewLine,b.Original.Select(x=>$"{x.Order}. {x.Name}"))});
        StyleDialog(f);f.Show(this);
    }
    async Task CleanupProof(){
        // Development proof only: inspect exact Delete prompt, then Cancel; stage a no-action Add draft and discard.
        var receipt=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","cleanup-proof-receipt.json");
        mergeTransaction=true; web.Enabled=false;
        try{
            var path=Directory.GetFiles(MergeSafety.DirectoryPath,"*.pcbackup").OrderByDescending(File.GetLastWriteTimeUtc).First();
                        var b=MergeSafety.Load(path);
            for(int i=0;i<60;i++){
                if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")){var r=await Read<Result>(Scripts.FilterList,"filters");if(r.Ok)break;}
                if(i==59)throw new InvalidOperationException("Signed-in filters page not ready.");
                await Task.Delay(400);
            }
            var actual=await Fresh(b.AccountRoute);
                        b=CleanupSafety.RebaseOrder(b,actual)??b;
            if(!CleanupSafety.IsCleanupState(b,actual)){
                var exp=MergeSafety.Target(b);
                File.WriteAllText(receipt,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,verified=false,expected=exp.Length,actual=actual.Length,differences=exp.Select((f,i)=>new{order=i+1,missing=actual.All(x=>x.Id!=f.Id),name=actual.SingleOrDefault(x=>x.Id==f.Id)?.Name!=f.Name,state=actual.SingleOrDefault(x=>x.Id==f.Id)?.Enabled!=f.Enabled,position=actual.SingleOrDefault(x=>x.Id==f.Id)?.Order!=f.Order,script=MergeSafety.Norm(actual.SingleOrDefault(x=>x.Id==f.Id)?.Sieve)!=MergeSafety.Norm(f.Sieve)}).Where(x=>x.missing||x.name||x.state||x.position||x.script).ToArray()}));
                Say("Cleanup proof stopped: current state differs from completed merge.");return;
            }
            var original=actual.First(x=>b.Candidate.Members.Skip(1).Any(y=>y.Id==x.Id)&&!x.Enabled);
            await Act(CleanupScripts.DeleteMenu(original));
            var opened=await WaitFor(CleanupScripts.OpenDelete(original));if(!opened.Ok)throw new InvalidOperationException(opened.Error);
            var dialog=await WaitFor(CleanupScripts.ConfirmDelete(original,false));if(!dialog.Ok)throw new InvalidOperationException(dialog.Error);
            await Act("""
(()=>{const ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(d=>d.getClientRects().length&&d.innerText.includes('Delete filter?'));const bs=[...new Set(ds.flatMap(d=>[...d.querySelectorAll('button')]))].filter(b=>b.getClientRects().length&&!b.disabled&&b.textContent.trim()==='Cancel');if(bs.length!==1)return {ok:false,error:'Delete Cancel not identified'};bs[0].click();return {ok:true};})()
""");
            await Task.Delay(400);
            await Act(CleanupScripts.OpenAdd);
            const string name="Temporary recovery staging preview";
            var named=await WaitFor(CleanupScripts.NameNew(name));if(!named.Ok)throw new InvalidOperationException(named.Error);
            await Task.Delay(350);await Act(CleanupScripts.CodeNew(name));await Task.Delay(500);await Act(CleanupScripts.SaveNew(name,false));
            await Act("""
(()=>{const d=document.querySelector('.advanced-filter-modal');const b=d?[...d.querySelectorAll('button')].filter(x=>x.textContent.trim()==='Cancel'&&x.getClientRects().length&&!x.disabled):[];if(!d?.innerText.includes('Add Sieve filter')||b.length!==1)return {ok:false,error:'Add Cancel unavailable'};b[0].click();return {ok:true};})()
""");
            var discarded=await WaitFor("""
(()=>{const ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(x=>x.getClientRects().length&&x.innerText.includes('Are you sure you want to close?')&&x.innerText.includes('discard'));const b=[...new Set(ds.flatMap(x=>[...x.querySelectorAll('button')]))].filter(x=>x.textContent.trim()==='Discard'&&!x.disabled&&x.getClientRects().length);if(b.length!==1)return {ok:false,error:'Discard confirmation unavailable'};b[0].click();return {ok:true};})()
""");
            if(!discarded.Ok||!(await WaitFor(WriteScripts.Settled,35)).Ok)throw new InvalidOperationException("Add discard not verified.");
            var verified=await Fresh(b.AccountRoute);if(!MergeSafety.SameList(actual,verified))throw new InvalidOperationException("Actual filter state changed during cleanup proof.");
            File.WriteAllText(receipt,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,deletePrompt=true,addStaged=true,unchanged=true,filters=verified.Length,disabledOriginals=b.Candidate.Members.Skip(1).Count(x=>verified.Any(y=>y.Id==x.Id&&!y.Enabled))}));
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=4;Say("Cleanup and recreation dialogs verified without deleting or creating a filter.");
        }catch(Exception ex){File.WriteAllText(receipt,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,verified=false,error=ex.Message}));Say("Cleanup proof stopped: "+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task CleanupSelected(){
        using var choose=new OpenFileDialog{Title="Select the completed merge recovery file",Filter="Proton Companion recovery (*.pcbackup)|*.pcbackup",InitialDirectory=MergeSafety.DirectoryPath};
        if(choose.ShowDialog(this)!=DialogResult.OK)return;
        var b=MergeSafety.Load(choose.FileName);
        mergeTransaction=true;web.Enabled=false;
        try{
            var current=await Fresh(b.AccountRoute);
            var adapted=CleanupSafety.RebaseOrder(b,current)??throw new InvalidOperationException("The merged filter and all remaining originals must match the backup plan. Unrelated order changes are accepted only outside the merged range.");
            bool changedOrder=!MergeSafety.SameList(b.Original,adapted.Original);
            if(changedOrder){if(MessageBox.Show(this,"Unrelated filters have been reordered outside this merge; their content and state still match. Preserve their current order and save a new encrypted recovery file before cleanup?","Preserve current unrelated order",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;b=adapted;MergeSafety.Save(b);}
            int count=b.Candidate.Members.Skip(1).Count(x=>current.Any(y=>y.Id==x.Id));
            if(count==0){Say("All merged originals have already been removed.");return;}
            if(MessageBox.Show(this,$"Permanently delete {count} disabled original filter(s) from the verified '{b.Candidate.Name}' merge?\n\nThe combined rule stays enabled. Your encrypted backup remains. Restoring deleted rules requires recreating them with new Proton IDs and repositioning them. No existing mail is processed.\n\nDelete the disabled originals?","Confirm deletion of merged originals",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            var after=await DeleteOriginals(b,current);tabs.SelectedTab=inventory;Say($"Cleanup verified: {count} disabled originals deleted, {after.Length} filters remain. Recovery file preserved.");
        }finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task<FilterEntry[]> AddPlaceholder(FilterEntry original,FilterEntry[] before){
        if(!MergeSafety.SameList(await Metadata(),before,false))throw new InvalidOperationException("Filter list changed before recreation.");
        await Act(CleanupScripts.OpenAdd);
        var named=await WaitFor(CleanupScripts.NameNew(original.Name));if(!named.Ok)throw new InvalidOperationException(named.Error);
        await Task.Delay(300);await Act(CleanupScripts.CodeNew(original.Name));await Task.Delay(500);await Act(CleanupScripts.SaveNew(original.Name));
        if(!(await WaitFor(WriteScripts.Settled,65)).Ok)throw new InvalidOperationException("Proton did not close the new-rule editor; no additional writes attempted.");
        for(int i=0;i<45;i++){
            var now=await Metadata();var extra=now.Where(x=>before.All(y=>y.Id!=x.Id)).ToArray();
            if(extra.Length==1&&extra[0].Name==original.Name&&now.Length==before.Length+1&&MergeSafety.SameList(CleanupSafety.Renumber(now.Where(x=>x.Id!=extra[0].Id)),before,false)){
                var verified=await Fresh(transactionRoute);
                var newRow=verified.Single(x=>x.Id==extra[0].Id);
                if(MergeSafety.Norm(newRow.Sieve)!=MergeSafety.Norm(CleanupSafety.Placeholder))throw new InvalidOperationException("Recreated draft is not the no-action placeholder; manual review needed.");
                if(newRow.Enabled){await ToggleExact(newRow,verified);verified=verified.Select(x=>x.Id==newRow.Id?x with{Enabled=false}:x).ToArray();}
                return verified;
            }
            await Task.Delay(300);
        }
        throw new InvalidOperationException("New recovery placeholder not verified. Refresh before retrying.");
    }
    async Task<FilterEntry[]> DragAdjacent(FilterEntry source,FilterEntry target,FilterEntry[] before){
        if(source.Enabled||Math.Abs(source.Order-target.Order)!=1||!MergeSafety.SameList(await Metadata(),before,false))throw new InvalidOperationException("Only a disabled recreated placeholder can be moved.");
        var p=await Act(CleanupScripts.DragPoints(source,target));using var parsed=JsonDocument.Parse(p.Value!);
        double x=parsed.RootElement.GetProperty("x").GetDouble(),y=parsed.RootElement.GetProperty("y").GetDouble(),ty=parsed.RootElement.GetProperty("ty").GetDouble();
        async Task Mouse(string type,double yy,int buttons){
            ConfirmRoute();await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",JsonSerializer.Serialize(new{type,x,y=yy,button=type=="mouseMoved"?"none":"left",buttons,clickCount=type=="mouseMoved"?0:1}));ConfirmRoute();
        }
        await Mouse("mouseMoved",y,0);await Mouse("mousePressed",y,1);
        try{for(int i=1;i<=8;i++){await Mouse("mouseMoved",y+(ty-y)*i/8.0,1);await Task.Delay(65);}}finally{await Mouse("mouseReleased",ty,0);}
        var ordered=before.ToList();ordered.RemoveAt(source.Order-1);ordered.Insert(target.Order-1,source);
        var expect=CleanupSafety.Renumber(ordered);await WaitMeta(expect);return expect;
    }
    async Task RestoreDeleted(MergeBackup b,FilterEntry[] actual){
        var map=CleanupSafety.RecoveryMap(b,actual);
        foreach(var old in b.Candidate.Members.Skip(1)){
            if(!map.ContainsKey(old.Id)){
                Say($"Recreating a no-action recovery placeholder ({map.Count}/{b.Original.Length})...");
                actual=await AddPlaceholder(old,actual);map=CleanupSafety.RecoveryMap(b,actual);
            }
        }
        // Only move recreated no-action placeholders. Existing ordered rules never move relative to one another.
        foreach(var old in b.Candidate.Members.Skip(1)){
            map=CleanupSafety.RecoveryMap(b,actual);var f=map[old.Id];
            if(f.Id==old.Id||f.Order==old.Order)continue;
            if(MergeSafety.Norm(f.Sieve)!=MergeSafety.Norm(CleanupSafety.Placeholder))throw new InvalidOperationException("Recreated rule has been edited; manually place it at its original position before retrying.");
            if(f.Enabled){await ToggleExact(f,actual);actual=actual.Select(x=>x.Id==f.Id?x with{Enabled=false}:x).ToArray();}
            try{
                while((f=actual.Single(x=>x.Id==f.Id)).Order!=old.Order){
                    var target=actual[f.Order-1+Math.Sign(old.Order-f.Order)];
                    Say("Repositioning disabled recovery placeholders...");
                    actual=await DragAdjacent(f,target,actual);
                }
            }catch(Exception){ShowRecoveryOrder(b);throw new InvalidOperationException("Automatic reorder was not verified. Recreated placeholders are harmless and the merged rule remains active. In Proton connection, move the recreated rules to their original order using the backup and retry Restore from backup.");}
        }
        actual=await Fresh(b.AccountRoute);map=CleanupSafety.RecoveryMap(b,actual);
        if(b.Original.Any(x=>!map.TryGetValue(x.Id,out var m)||m.Order!=x.Order)){ShowRecoveryOrder(b);throw new InvalidOperationException("Order differs. Keep the combined rule active; rearrange the disabled recreated rules and retry.");}
        foreach(var old in b.Candidate.Members.Skip(1)){
            var f=actual[old.Order-1];
            if(!f.Enabled){await ToggleExact(f,actual);actual=actual.Select(x=>x.Id==f.Id?x with{Enabled=true}:x).ToArray();f=actual[old.Order-1];}
            var restored=old with{Id=f.Id};
            if(!MergeSafety.Same(restored,f)){await EditExact(f,restored,actual);actual=actual.Select(x=>x.Id==f.Id?restored:x).ToArray();}
        }
        // Re-read all restored rules before reverting the combined anchor.
        actual=await Fresh(b.AccountRoute);map=CleanupSafety.RecoveryMap(b,actual);
        if(b.Candidate.Members.Skip(1).Any(x=>!map.TryGetValue(x.Id,out var f)||!MergeSafety.Same(f,x with{Id=f.Id})))throw new InvalidOperationException("Recreated coverage not verified; combined rule retained.");
        var anchor=b.Candidate.Members[0];var current=map[anchor.Id];
        if(!MergeSafety.Same(anchor,current))await EditExact(current,anchor,actual);
        if(!CleanupSafety.Restored(b,await Fresh(b.AccountRoute)))throw new InvalidOperationException("Restored definitions, order or state differ from the backup.");
        tabs.SelectedTab=inventory;Say("Recovery verified: original rules, scripts, state and ordering restored. Deleted filters have new Proton IDs.");
    }
}
