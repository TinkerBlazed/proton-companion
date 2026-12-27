using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace ProtonCompanion;

internal record MergeBackup(string AccountRoute,FilterEntry[] Original,MergeCandidate Candidate,DateTimeOffset Created);
internal static class MergeSafety {
    public static string Norm(string? s)=>(s??"").Replace("\r\n","\n").TrimEnd();
    public static bool Same(FilterEntry a,FilterEntry b,bool codes=true)=>a.Id==b.Id&&a.Name==b.Name&&a.Order==b.Order&&a.Enabled==b.Enabled&&(!codes||Norm(a.Sieve)==Norm(b.Sieve));
    public static bool SameList(FilterEntry[] a,FilterEntry[] b,bool codes=true)=>a.Length==b.Length&&a.Zip(b).All(z=>Same(z.First,z.Second,codes));
    public static FilterEntry[] Target(MergeBackup b,bool retire=true)=>b.Original.Select(f=>f.Id==b.Candidate.Members[0].Id?f with{Name=b.Candidate.Name,Sieve=b.Candidate.Draft}:retire&&b.Candidate.Members.Any(x=>x.Id==f.Id)?f with{Enabled=false}:f).ToArray();
    public static bool Recoverable(MergeBackup b,FilterEntry[] current){
        if(current.Length!=b.Original.Length)return false;
        var target=Target(b);
        return current.Select((f,i)=>Same(f,b.Original[i])||Same(f,target[i])).All(x=>x);
    }
    public static void Validate(MergeBackup b){
        if(!MailRules.IsSettings(new Uri(b.AccountRoute),"filters")||b.Original.Any(x=>x.Sieve==null)||!b.Candidate.Enabled||b.Candidate.Members.Length<2)throw new InvalidOperationException("Only fully captured enabled groups can be merged.");
        var candidates=b.Candidate.TargetId!=null?new[]{SieveMerge.SelectTarget(b.Original,b.Candidate.TargetId,b.Candidate.Members.Select(x=>x.Id),out _,b.Candidate.NormalizeToTarget)}:b.Candidate.Manual?new[]{SieveMerge.Select(b.Original,b.Candidate.Members.Select(x=>x.Id),b.Candidate.Name,out _)}:SieveMerge.Review(b.Original).Candidates;var matching=candidates.Any(c=>c!=null&&c.Name==b.Candidate.Name&&c.Draft==b.Candidate.Draft&&c.PriorityRisk==b.Candidate.PriorityRisk&&c.NormalizeToTarget==b.Candidate.NormalizeToTarget&&(c.ActionChangeNames??[]).SequenceEqual(b.Candidate.ActionChangeNames??[])&&SameList(c.Members,b.Candidate.Members));
        if(!matching||b.Original.Any(f=>f.Id!=b.Candidate.Members[0].Id&&f.Name.Trim().Equals(b.Candidate.Name.Trim(),StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("Candidate changed or its combined name is already in use.");
    }
    public static string DirectoryPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","MergeBackups");
    public static string Save(MergeBackup b){
        Validate(b);Directory.CreateDirectory(DirectoryPath);
        var path=Path.Combine(DirectoryPath,$"merge-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.pcbackup");
        var encrypted=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(b),null,DataProtectionScope.CurrentUser);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);stream.Write(encrypted);stream.Flush(true);return path;
    }
    public static MergeBackup Load(string path){
        var b=JsonSerializer.Deserialize<MergeBackup>(ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser))??throw new InvalidOperationException("Invalid recovery file.");
        Validate(b);return b;
    }
    public static void Tests(){
        int n=0;void Check(bool v){if(!v)throw new Exception("Merge transaction check failed "+n);n++;}
        var a=new FilterEntry("a","News: A",true,1,"require \"fileinto\"; if true {fileinto \"News\";}");
        var c=new FilterEntry("b","News: B",true,2,"require \"fileinto\"; if false {fileinto \"News\";}");
        var other=new FilterEntry("other","Unrelated",true,3,"keep;");
        var all=new[]{a,c,other};var b=new MergeBackup("https://account.proton.me/u/0/mail/filters",all,SieveMerge.Review(all).Candidates.Single(),DateTimeOffset.UtcNow);
        Validate(b);Check(SameList(all,b.Original));var saved=Target(b,false);var retired=Target(b);Check(saved[1].Enabled);Check(!retired[1].Enabled);Check(Same(retired[2],other));Check(retired[0].Order==1&&retired[0].Enabled);Check(Recoverable(b,saved));Check(Recoverable(b,retired));Check(Recoverable(b,all));Check(!Recoverable(b,[saved[0],c,other with{Enabled=false}]));Check(!Recoverable(b,[saved[0],c with{Sieve="keep;"},other]));
        var cipher=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(b),null,DataProtectionScope.CurrentUser);
        var recovered=JsonSerializer.Deserialize<MergeBackup>(ProtectedData.Unprotect(cipher,null,DataProtectionScope.CurrentUser));Check(recovered!=null&&SameList(recovered.Original,all));
        Console.WriteLine($"{n} transaction and encrypted recovery checks passed.");
    }
}

internal static class WriteScripts {
    static string With(string js,object values)=>js.Replace("__ARGS__",JsonSerializer.Serialize(values));
    public static string Name(FilterEntry old,FilterEntry next)=>With("""
(()=>{
 const q=__ARGS__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]');
 if(!d?.innerText.includes('Edit Sieve filter')||!n||n.value!==q.oldName)return {ok:false,error:'Unexpected editor name; no save performed.'};
 Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(n,q.name);n.dispatchEvent(new Event('input',{bubbles:true}));return {ok:true};
})()
""",new{oldName=old.Name,name=next.Name});
    public static string Code(FilterEntry old,FilterEntry next)=>With("""
(()=>{
 const q=__ARGS__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]'),cm=d?.querySelector('.CodeMirror')?.CodeMirror;
 const norm=s=>s.replace(/\r\n/g,'\n').trimEnd();
 if(!d?.innerText.includes('Edit Sieve filter')||n?.value!==q.name||!cm||norm(cm.getValue())!==norm(q.oldCode))return {ok:false,error:'Unexpected editor content; no save performed.'};
 cm.replaceRange(q.code,{line:0,ch:0},{line:cm.lastLine(),ch:cm.getLine(cm.lastLine()).length},'+input');return {ok:true};
})()
""",new{name=next.Name,oldCode=old.Sieve,code=next.Sieve});
    public static string Check(FilterEntry next)=>Save(next,false);
    public static string Save(FilterEntry next,bool commit=true)=>With("""
(()=>{
 const q=__ARGS__,d=document.querySelector('.advanced-filter-modal'),n=d?.querySelector('input[data-testid="filter-modal:name-input"]'),cm=d?.querySelector('.CodeMirror')?.CodeMirror;
 const norm=s=>s.replace(/\r\n/g,'\n').trimEnd();
 if(!d?.innerText.includes('Edit Sieve filter')||n?.value!==q.name||!cm||norm(cm.getValue())!==norm(q.code))return {ok:false,error:'Staged name or script differs; no save performed.'};
 const b=[...d.querySelectorAll('button[type=submit]')].filter(x=>x.textContent.trim()==='Save'&&!x.disabled&&x.getClientRects().length);
 if(b.length!==1)return {ok:false,error:'Proton Save unavailable; no save performed.'};if(q.commit)b[0].click();return {ok:true};
})()
""",new{name=next.Name,code=next.Sieve,commit});
    public static string Toggle(FilterEntry expected)=>With("""
(()=>{
 const q=__ARGS__,table=[...document.querySelectorAll('table')].filter(t=>t.querySelector('caption')?.textContent.trim()==='Filters');
 if(table.length!==1||document.querySelector('[role=dialog]'))return {ok:false,error:'Unexpected table or dialog; no toggle performed.'};
 const rows=[...table[0].querySelectorAll('tbody tr')].filter(r=>r.getClientRects().length);
 const r=rows[q.order-1],t=r?.cells[1]?.querySelector('input[type=checkbox][id^="item-"]');
 if(!t||t.id!==q.id||r.cells[1].querySelector('div[title]')?.title!==q.name||t.checked!==q.enabled||t.disabled)return {ok:false,error:'Filter row changed or unavailable; no toggle performed.'};
 t.click();return {ok:true};
})()
""",new{id=expected.Id,name=expected.Name,order=expected.Order,enabled=expected.Enabled});
    public const string Settled="(()=>({ok:![...document.querySelectorAll('.advanced-filter-modal,[role=dialog],dialog')].some(d=>d.getClientRects().length&&getComputedStyle(d).visibility!=='hidden'&&d.querySelector('.CodeMirror'))}))()";
}

internal sealed partial class MainForm {
    readonly Button applyMerge=new(){Text="Merge selected rules...",AutoSize=true,MinimumSize=new(160,36),Enabled=false};
    readonly Button restoreMerge=new(){Text="Restore from backup...",AutoSize=true,MinimumSize=new(160,36)};
    string? transactionRoute,capturedRoute;
    bool mergeTransaction;
    void AddMergeActions(Panel panel){
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=false,Height=56,Padding=new Padding(8)};
        buttons.Controls.Add(manualMerge);buttons.Controls.Add(applyMerge);buttons.Controls.Add(restoreMerge);buttons.Controls.Add(cleanupMerge);
        panel.Controls.Add(buttons);buttons.BringToFront();
        manualMerge.Click+=(s,e)=>ChooseManualMerge();applyMerge.Click+=async(s,e)=>await Guard(ApplySelected);
        restoreMerge.Click+=async(s,e)=>await Guard(RestoreSelected);cleanupMerge.Click+=async(s,e)=>await Guard(CleanupSelected);
        merges.SelectionChanged+=(s,e)=>RefreshMergeButtons();
        FormClosing+=(s,e)=>{if(mergeTransaction){e.Cancel=true;closing=false;Say("Please wait for the merge or restore to finish.");}};
    }
    void RefreshMergeButtons(){
        applyMerge.Enabled=initialized&&!busy&&definitionsVerified&&merges.SelectedRows.Count==1&&merges.SelectedRows[0].Tag is MergeCandidate m&&m.Enabled&&!NameConflict(m);
        manualMerge.Enabled=initialized&&!busy&&definitionsVerified;restoreMerge.Enabled=initialized&&!busy;cleanupMerge.Enabled=initialized&&!busy;RefreshFilterButtons();
    }
    void ConfirmRoute(){
        if(web.Source==null||transactionRoute==null||web.Source.GetLeftPart(UriPartial.Path)!=transactionRoute)throw new InvalidOperationException("The Proton account or settings page changed. Stopped; use the saved recovery file if needed.");
    }
    async Task<Capture> Act(string script){
        ConfirmRoute();
        var guard="(()=>{if(location.href.split(/[?#]/)[0]!=="+JsonSerializer.Serialize(transactionRoute)+")return {ok:false,error:'Account route changed'};return ("+script+");})()";
        var r=await Read<Capture>(guard,"filters");ConfirmRoute();
        if(!r.Ok)throw new InvalidOperationException(r.Error??"Proton control unavailable.");return r;
    }
    async Task<FilterEntry[]> Fresh(string? expectedRoute=null){
        definitionsVerified=false;capturedAt=null;capturedRoute=null;data=[];UpdateInventory();
        tabs.SelectedTab=connection;
        string route=expectedRoute??$"https://account.proton.me/u/{accountSlot}/mail/filters";
                var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs> completed=(s,e)=>completion.TrySetResult(e.IsSuccess);
        web.CoreWebView2.NavigationCompleted+=completed;
        try{web.CoreWebView2.Navigate(route);if(!await completion.Task.WaitAsync(TimeSpan.FromSeconds(35)))throw new InvalidOperationException("Proton settings navigation failed.");}
        finally{web.CoreWebView2.NavigationCompleted-=completed;}
        await Task.Delay(600);
        for(int i=0;i<60;i++){
            if(web.Source!=null&&web.Source.GetLeftPart(UriPartial.Path)==route){
                try{var ready=await Read<Result>(Scripts.FilterList,"filters");if(ready.Ok)break;}catch(InvalidOperationException){}
            }
            if(i==59)throw new InvalidOperationException("Could not reload the same account's filter list.");
            await Task.Delay(350);
        }
        transactionRoute=route;
        await CaptureDefinitions();ConfirmRoute();
        tabs.SelectedTab=connection;return data.ToArray();
    }
    async Task<FilterEntry[]> Metadata(){
        ConfirmRoute();var r=await Read<Result>(Scripts.FilterList,"filters");ConfirmRoute();if(!r.Ok)throw new InvalidOperationException(r.Error);return r.Filters??[];
    }
    async Task WaitMeta(FilterEntry[] expected){
        for(int i=0;i<45;i++){var got=await Metadata();if(MergeSafety.SameList(got,expected,false))return;await Task.Delay(300);}
        throw new InvalidOperationException("Proton did not confirm the expected ordered filter state. Do not retry blindly; refresh and inspect the backup.");
    }
    async Task StageExact(FilterEntry old,FilterEntry next,FilterEntry[] before){
        if(!MergeSafety.SameList(await Metadata(),before,false))throw new InvalidOperationException("The filter list changed; edit canceled.");
        var menu=await Act(Scripts.OpenMenu(old));
        if(menu.Value!="direct"){var edit=await WaitFor(Scripts.OpenSieve(old));if(!edit.Ok)throw new InvalidOperationException(edit.Error);}
        var read=await WaitFor(Scripts.ReadSieve);
        if(!read.Ok||MergeSafety.Norm(read.Value)!=MergeSafety.Norm(old.Sieve))throw new InvalidOperationException("Original script changed; nothing saved.");
        if(old.Name!=next.Name){await Act(WriteScripts.Name(old,next));await Task.Delay(350);}
        await Act(WriteScripts.Code(old,next));await Task.Delay(500);
        await Act(WriteScripts.Check(next));
    }
    async Task EditExact(FilterEntry old,FilterEntry next,FilterEntry[] before){
        await StageExact(old,next,before);
        await Act(WriteScripts.Save(next)); // official Proton Save validates Sieve before the update
        if(!(await WaitFor(WriteScripts.Settled,65)).Ok)throw new InvalidOperationException("Proton has not confirmed Save. Original companion rules were not disabled. Inspect the editor.");
        await WaitMeta(before.Select(x=>x.Id==old.Id?next:x).ToArray());
    }
    async Task ToggleExact(FilterEntry f,FilterEntry[] before){
        if(!MergeSafety.SameList(await Metadata(),before,false))throw new InvalidOperationException("Filter list changed; toggle canceled.");
        await Act(WriteScripts.Toggle(f));await WaitMeta(before.Select(x=>x.Id==f.Id?x with{Enabled=!x.Enabled}:x).ToArray());
    }
    async Task StageProof(){
        // Explicit developer mode: capture, stage in official editor, discard and verify. Never Save or toggle.
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","stage-proof-receipt.json");
        mergeTransaction=true;web.Enabled=false;
        try{
                        for(int i=0;i<60;i++){
                if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")){
                    var r=await Read<Result>(Scripts.FilterList,"filters");if(r.Ok)break;
                }
                if(i==59)throw new InvalidOperationException("Signed-in filters page not ready.");
                await Task.Delay(400);
            }
            var original=await Fresh(web.Source!.GetLeftPart(UriPartial.Path));
            var candidate=SieveMerge.Review(original).Candidates.FirstOrDefault(c=>c.Enabled)??throw new InvalidOperationException("No eligible candidate.");
            var backup=new MergeBackup(transactionRoute!,original,candidate,DateTimeOffset.UtcNow);MergeSafety.Validate(backup);
            await StageExact(candidate.Members[0],MergeSafety.Target(backup,false)[candidate.Members[0].Order-1],original);
            await Act(Scripts.CloseSieve);
            var discarded=await WaitFor("""
(()=>{const d=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(x=>x.getClientRects().length&&x.innerText.includes('Are you sure you want to close?')&&x.innerText.includes('discard'));
const b=[...new Set(d.flatMap(x=>[...x.querySelectorAll('button')]))].filter(x=>x.textContent.trim()==='Discard'&&!x.disabled&&x.getClientRects().length);
if(b.length!==1)return {ok:false,error:'Proton discard confirmation unavailable'};b[0].click();return {ok:true};})()
""");
            if(!discarded.Ok)throw new InvalidOperationException(discarded.Error);if(!(await WaitFor(WriteScripts.Settled,35)).Ok)throw new InvalidOperationException("Discard was clicked but editor still visible.");
            if(!MergeSafety.SameList(await Fresh(backup.AccountRoute),original))throw new InvalidOperationException("Original state differs after staging.");
            File.WriteAllText(path,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,staged=true,discarded=true,unchanged=true,members=candidate.Members.Length,filters=original.Length}));
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=4;Say("Staging and discard verified. No filter was saved or disabled.");
        }catch(Exception ex){File.WriteAllText(path,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,staged=false,error=ex.Message}));Say("Staging stopped: "+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task ApplySelected(){
        if(!definitionsVerified||merges.SelectedRows.Count!=1||merges.SelectedRows[0].Tag is not MergeCandidate m||!m.Enabled)throw new InvalidOperationException("Select a verified enabled group.");
        var original=data.ToArray();
        var route=capturedRoute??throw new InvalidOperationException("Read and verify filter definitions again.");
        var backup=new MergeBackup(route,original,m,DateTimeOffset.UtcNow);MergeSafety.Validate(backup);
        if(m.NormalizeToTarget&&MessageBox.Show(this,"This explicitly changes the listed source rules to the target filter's actions and spam handling:\n\n"+string.Join("\n",m.ActionChangeNames??[])+"\n\nMessages matching these conditions may be routed or classified differently from before. Review the full draft. Accept these behavior changes?","Confirm target behavior",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(m.PriorityRisk&&MessageBox.Show(this,"Combining these selected nonadjacent rules moves later conditions to the first rule's position. The following enabled rules may have different matching priority:\n\n"+string.Join("\n",m.CrossingNames??[])+"\n\nThe other filters will remain unchanged, but messages matching both could be routed differently. Accept this priority change?","Confirm rule priority change",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(MessageBox.Show(this,$"Merge {m.Members.Length} enabled filters into '{m.Name}'?\n\nThe selected target keeps its position and is edited through Proton. Proton validates the draft on Save. After a verified readback, the remaining {m.Members.Length-1} rules will be disabled, not deleted. No existing messages are processed. An encrypted recovery file is saved first.\n\nContinue?","Confirm filter merge",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        mergeTransaction=true;web.Enabled=false;
        string? recovery=null;
        try{
            Say("Re-reading all filters before any changes...");
            if(!MergeSafety.SameList(await Fresh(route),original))throw new InvalidOperationException("Your settings changed since the preview. Review the refreshed list.");
            recovery=MergeSafety.Save(backup);
            var target=MergeSafety.Target(backup);var intermediate=MergeSafety.Target(backup,false);
            Say("Backup saved. Opening and validating the combined draft in Proton...");
            await EditExact(m.Members[0],intermediate[m.Members[0].Order-1],original);
            var actual=await Fresh(route);
            if(!MergeSafety.SameList(actual,intermediate))throw new InvalidOperationException("Saved rule or surrounding rules did not match the draft. No originals disabled.");
            int retired=0;foreach(var member in m.Members.Skip(1)){
                Say($"Verified combined rule; disabling original {++retired} of {m.Members.Length-1}...");
                await ToggleExact(actual[member.Order-1],actual);
                actual=actual.Select(x=>x.Id==member.Id?x with{Enabled=false}:x).ToArray();
            }
            if(!MergeSafety.SameList(await Fresh(route),target))throw new InvalidOperationException("Final state differs from expected; review the recovery file.");
            tabs.SelectedTab=inventory;Say($"Merge verified: {m.Members.Length} -> 1 enabled rule. Originals disabled, not deleted. Restore from backup is available.");
        }catch(Exception ex){Say((recovery!=null?"Recovery saved. ":"No changes authorized beyond this plan. ")+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task RestoreSelected(){
        using var choose=new OpenFileDialog{Title="Select the encrypted merge recovery file",Filter="Proton Companion recovery (*.pcbackup)|*.pcbackup",InitialDirectory=MergeSafety.DirectoryPath};
        if(choose.ShowDialog(this)!=DialogResult.OK)return;
        var b=MergeSafety.Load(choose.FileName);
        if(MessageBox.Show(this,$"Restore the {b.Candidate.Members.Length} original rules from this recovery file? Deleted originals will be recreated with new IDs in their original positions. The current rules must match the saved original or expected merged state. No existing messages are processed.","Confirm recovery",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        mergeTransaction=true;web.Enabled=false;
        try{
            var actual=await Fresh(b.AccountRoute);
                        if(!MergeSafety.Recoverable(b,actual)){
                var adapted=CleanupSafety.RebaseOrder(b,actual);
                if(adapted!=null&&!MergeSafety.SameList(b.Original,adapted.Original)){
                    if(MessageBox.Show(this,"Unrelated filters have been reordered outside this merge. Preserve their present order during restoration? A fresh encrypted recovery file will retain that order.","Preserve current unrelated order",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    b=adapted;MergeSafety.Save(b);
                }
                if(!MergeSafety.Recoverable(b,actual)){await RestoreDeleted(b,actual);return;}
            }
            foreach(var member in b.Candidate.Members.Skip(1)){
                var f=actual[member.Order-1];if(!f.Enabled){await ToggleExact(f,actual);actual=actual.Select(x=>x.Id==f.Id?x with{Enabled=true}:x).ToArray();}
            }
            var anchor=b.Candidate.Members[0];var current=actual[anchor.Order-1];
            if(!MergeSafety.Same(current,anchor))await EditExact(current,anchor,actual);
            if(!MergeSafety.SameList(await Fresh(b.AccountRoute),b.Original))throw new InvalidOperationException("Original state not fully verified; inspect the recovery file.");
            tabs.SelectedTab=inventory;Say("Restore verified. All original filter names, scripts, order and enabled states match the backup.");
        }finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
}
