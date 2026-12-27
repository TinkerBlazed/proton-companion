using System.Text.Json;
using System.Windows.Forms;

namespace ProtonCompanion;
internal sealed partial class MainForm {
    readonly Button refreshFilters=new(){Text="Refresh filters",AutoSize=true,MinimumSize=new(120,36)};
    readonly Button addToFilter=new(){Text="Add to selected...",AutoSize=true,MinimumSize=new(130,36)};
    readonly Button inspectFilter=new(){Text="Inspect / split...",AutoSize=true,MinimumSize=new(130,36)};
    readonly Button restoreSplit=new(){Text="Restore split...",AutoSize=true,MinimumSize=new(125,36)};
    void AddFilterActions(Panel panel){
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=false,Height=56,Padding=new Padding(8),WrapContents=true};
        buttons.Controls.AddRange([refreshFilters,addToFilter,inspectFilter,restoreSplit]);
        panel.Controls.Add(buttons);buttons.BringToFront();
        refreshFilters.Click+=async(s,e)=>await Guard(RefreshFilters);
        addToFilter.Click+=(s,e)=>ChooseTargetMerge();
        inspectFilter.Click+=async(s,e)=>{var plan=ChooseSplit();if(plan!=null)await Guard(()=>ApplySplit(plan));};
        restoreSplit.Click+=async(s,e)=>await Guard(RestoreSplit);
        filters.SelectionChanged+=(s,e)=>RefreshFilterButtons();
    }
    string DescribeBehaviorChanges(MergeCandidate m){
        var target=SieveMerge.Parse(m.Members[0],out _)!;
        var lines=new List<string>{$"TARGET: {target.Entry.Name}; {(target.Guard.Length>0?"spam guard present":"no spam guard")}\r\n{target.Actions}"};
        foreach(var f in m.Members.Skip(1)){var r=SieveMerge.Parse(f,out _);if(r!=null&&(r.ActionKey!=target.ActionKey||r.Guard!=target.Guard))lines.Add($"CHANGE FROM #{f.Order} {f.Name}; {(r.Guard.Length>0?"spam guard present":"no spam guard")}\r\n{r.Actions}");}
        return string.Join("\r\n\r\n",lines);
    }
    bool NameConflict(MergeCandidate m)=>data.Any(x=>x.Id!=m.Members[0].Id&&x.Name.Trim().Equals(m.Name.Trim(),StringComparison.OrdinalIgnoreCase));
    FilterEntry? SelectedFilter=>filters.SelectedRows.Count==1?filters.SelectedRows[0].Tag as FilterEntry:null;
    void RefreshFilterButtons(){
        refreshFilters.Enabled=initialized&&!busy;restoreSplit.Enabled=initialized&&!busy;
        addToFilter.Enabled=initialized&&!busy&&definitionsVerified&&SelectedFilter is{Enabled:true};
        inspectFilter.Enabled=initialized&&!busy&&definitionsVerified&&SelectedFilter!=null;
    }
    async Task RefreshAtStartup(){
        // Signed-out users keep the official sign-in page; do not force a login or switch accounts.
        for(int i=0;i<16&&!closing;i++){
            if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")){
                var ready=await Read<Result>(Scripts.FilterList,"filters");
                if(ready.Ok){await RefreshFilters();return;}
            }
            await Task.Delay(300);
        }
        Say("Sign in if needed, then use Refresh filters to load the current inventory.");
    }
    async Task RefreshFilters(){
        var route=web.Source!=null&&MailRules.IsSettings(web.Source,"filters")?web.Source.GetLeftPart(UriPartial.Path):$"https://account.proton.me/u/{accountSlot}/mail/filters";
        mergeTransaction=true;web.Enabled=false;
        try{
            Say("Reloading current Proton filter settings...");
            await Fresh(route);
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=0;
            Say($"Refreshed {data.Count} current filters and their definitions. No rule saved or applied.");
        }finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    void ChooseTargetMerge(){
        if(!definitionsVerified||busy||SelectedFilter is not {Enabled:true} target)return;
        var source=SieveMerge.Parse(target,out var why);
        if(source==null){MessageBox.Show(this,"Selected filter cannot safely accept more conditions: "+why,"Unsupported filter",MessageBoxButtons.OK,MessageBoxIcon.Information);return;}
        var choices=data.Where(x=>x.Id!=target.Id&&x.Enabled).OrderBy(x=>x.Order).Select(x=>(Entry:x,Rule:SieveMerge.Parse(x,out _))).Where(x=>x.Rule!=null).ToArray();
        bool Compatible(SieveRule? r)=>r!=null&&r.ActionKey==source.ActionKey&&r.Guard==source.Guard;
        using var d=new Form{Text="Add filters to existing rule",Width=640,Height=540,MinimumSize=new(460,400),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var intro=new Label{Dock=DockStyle.Top,Height=70,Padding=new(12,8,8,0),Text=$"Target: #{target.Order} {target.Name}\nChoose enabled supported rules. Matching behavior is marked; different behavior requires an explicit choice. The target keeps its position."};
        var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false};
        foreach(var x in choices)list.Items.Add($"#{x.Entry.Order} {x.Entry.Name} — {(Compatible(x.Rule)?"Matching behavior":"Different actions/guard")}");
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new(8),FlowDirection=FlowDirection.RightToLeft};
        var btn=new Button{Text="Preview addition",AutoSize=true,Enabled=false};var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel,AutoSize=true};
        var note=new Label{Dock=DockStyle.Bottom,Height=72,Padding=new(8,4,8,0),Text=choices.Length==0?"No other supported enabled rules in the captured list.":"Select rules to append."};
        var normalize=new CheckBox{Dock=DockStyle.Bottom,AutoSize=true,Padding=new(8,4,8,4),Text="Use the target’s actions and spam handling for differing rules (changes behavior)"};
        bottom.Controls.AddRange([btn,cancel]);d.Controls.Add(list);d.Controls.Add(normalize);d.Controls.Add(note);d.Controls.Add(bottom);d.Controls.Add(intro);d.CancelButton=cancel;d.AcceptButton=btn;
        MergeCandidate? result=null;
        void Check(){
            result=SieveMerge.SelectTarget(data,target.Id,list.CheckedIndices.Cast<int>().Select(i=>choices[i].Entry.Id),out var reason,normalize.Checked);
            btn.Enabled=result!=null;
            note.Text=result==null?reason:result.NormalizeToTarget?$"Behavior change: {result.ActionChangeNames!.Length} differing rule(s) will adopt the target behavior; review separately.":result.PriorityRisk?"Compatible, but crosses enabled filters with differing or unknown actions. Review priority warning.":$"Adds {result.Members.Length-1} rules to the existing target.";
        }
        list.ItemCheck+=(s,e)=>d.BeginInvoke(new Action(Check));normalize.CheckedChanged+=(s,e)=>Check();btn.Click+=(s,e)=>{Check();if(result!=null)d.DialogResult=DialogResult.OK;};
        StyleDialog(d);if(d.ShowDialog(this)==DialogResult.OK&&result!=null)ShowManualCandidate(result);
    }
    SplitPlan? ChooseSplit(bool smoke=false){
        if(!definitionsVerified||busy||SelectedFilter is not FilterEntry source)return null;
        var parsed=SieveMerge.Parse(source,out var why);
        if(parsed==null){
            MessageBox.Show(this,"This script is outside the supported syntax: "+why+". The full Sieve source remains visible in the inventory; no split will be guessed.","Cannot safely split",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return null;
        }
        var branches=SieveMerge.Branches(parsed);
        using var d=new Form{Text=$"Inspect conditions — {source.Name}",Width=940,Height=690,MinimumSize=new(690,500),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var intro=new Label{Dock=DockStyle.Top,Height=78,Padding=new(10,8,10,0),Text=$"{branches.Length} independent matching alternative(s), same actions and spam guard. Select conditions to move into a new adjacent rule. AND/NOT groups remain whole. Original filter names cannot be recovered from Sieve alone."};
        var main=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new(900,450),SplitterDistance=420,Panel1MinSize=200,Panel2MinSize=240};
        var choose=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false,HorizontalScrollbar=true,Font=new Font("Consolas",10)};
        foreach(var branch in branches)choose.Items.Add(branch);
        main.Panel1.Controls.Add(choose);
        var drafts=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10)};
        main.Panel2.Controls.Add(drafts);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=1,Padding=new(10,8,10,8)};
        var nameLabel=new Label{Text="New filter name",AutoSize=true};
        var name=new TextBox{Dock=DockStyle.Top,Text=source.Name+": Extracted"};
        var resultLabel=new Label{AutoSize=true,Text="Choose one or more, but leave at least one in the original."};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        var apply=new Button{Text="Review split...",AutoSize=true,Enabled=false};
        var close=new Button{Text="Close",DialogResult=DialogResult.Cancel,AutoSize=true};
        buttons.Controls.AddRange([apply,close]);bottom.Controls.Add(nameLabel);bottom.Controls.Add(name);bottom.Controls.Add(resultLabel);bottom.Controls.Add(buttons);
        d.Controls.Add(main);d.Controls.Add(bottom);d.Controls.Add(intro);d.CancelButton=close;
        SplitPlan? result=null;
        void Update(){
            result=SieveMerge.PlanSplit(data.ToArray(),source.Id,choose.CheckedIndices.Cast<int>(),name.Text,out var reason);
            apply.Enabled=result!=null;
            resultLabel.Text=result==null?reason:$"{result.Selected.Length} selected; {result.BranchCount-result.Selected.Length} stay in the original. New rule will be adjacent.";
            drafts.Text=result==null?"CURRENT DEFINITION\n\n"+source.Sieve:"REMAINING ORIGINAL\n\n"+result.RemainingDraft+"\n\nEXTRACTED NEW RULE\n\n"+result.ExtractedDraft;
        }
        choose.ItemCheck+=(s,e)=>d.BeginInvoke(new Action(Update));name.TextChanged+=(s,e)=>Update();apply.Click+=(s,e)=>{Update();if(result!=null)d.DialogResult=DialogResult.OK;};
        Update();if(smoke)d.Shown+=(s,e)=>{choose.SetItemChecked(0,true);Update();if(!apply.Enabled||result==null||!drafts.Text.Contains("EXTRACTED NEW RULE"))throw new Exception("Split dialog synthetic check failed.");d.DialogResult=DialogResult.Cancel;d.Close();};StyleDialog(d);return d.ShowDialog(this)==DialogResult.OK?result:null;
    }
    async Task ApplySplit(SplitPlan p){
        if(!definitionsVerified)throw new InvalidOperationException("Refresh filters first.");
        var orig=data.ToArray();var route=capturedRoute??throw new InvalidOperationException("Refresh filters first.");
        var source=orig.Single(x=>x.Id==p.SourceId);var b=new SplitBackup(route,orig,p,DateTimeOffset.UtcNow);SplitSafety.Validate(b);
        if(MessageBox.Show(this,$"Extract {p.Selected.Length} of {p.BranchCount} conditions from '{source.Name}' into '{p.NewName}'?\n\nThe new rule is placed immediately after the original, with the same actions, spam guard and enabled state. The original stays intact until the new rule is verified. An encrypted recovery file is saved before any change. No existing mail will be processed.","Confirm split",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        mergeTransaction=true;web.Enabled=false;string? recovery=null;
        try{
            if(!MergeSafety.SameList(await Fresh(route),orig))throw new InvalidOperationException("Filters changed since preview. Review the refreshed list.");
            recovery=SplitSafety.Save(b);Say("Recovery saved. Creating a harmless placeholder...");
            var actual=await AddPlaceholder(new("pending",p.NewName,false,source.Order+1,CleanupSafety.Placeholder),orig);
            if(!SplitSafety.TryRecover(b,actual,out var added,out var reason)||added==null||added.Enabled||MergeSafety.Norm(added.Sieve)!=MergeSafety.Norm(CleanupSafety.Placeholder))throw new InvalidOperationException("Placeholder not safely verified: "+reason);
            string newId=added.Id;
            int Desired(FilterEntry[] entries){var old=entries.Single(x=>x.Id==source.Id);var newRow=entries.Single(x=>x.Id==newId);return old.Order+(newRow.Order<old.Order?0:1);}
            // Adjust only the disabled no-action placeholder. Never move a pre-existing rule.
            while((added=actual.Single(x=>x.Id==newId)).Order!=Desired(actual)){
                var target=actual[added.Order-1+Math.Sign(Desired(actual)-added.Order)];
                actual=await DragAdjacent(added,target,actual);
            }
            actual=await Fresh(route);added=actual.Single(x=>x.Id==newId);
            if(!SplitSafety.TryRecover(b,actual,out _,out reason)||added.Order!=actual.Single(x=>x.Id==source.Id).Order+1||added.Enabled||MergeSafety.Norm(added.Sieve)!=MergeSafety.Norm(CleanupSafety.Placeholder))throw new InvalidOperationException("Could not verify adjacent placeholder; original retained.");
            var extracted=added with{Sieve=p.ExtractedDraft};
            Say("Validating the extracted rule while disabled...");
            await EditExact(added,extracted,actual);
            var expect=actual.Select(x=>x.Id==newId?extracted:x).ToArray();
            actual=await Fresh(route);if(!MergeSafety.SameList(actual,expect))throw new InvalidOperationException("Extracted definition not verified; original retained.");
            if(source.Enabled){await ToggleExact(actual.Single(x=>x.Id==newId),actual);expect=actual.Select(x=>x.Id==newId?x with{Enabled=true}:x).ToArray();actual=await Fresh(route);if(!MergeSafety.SameList(actual,expect))throw new InvalidOperationException("Extracted rule enablement not verified; original retained.");}
            var anchor=actual.Single(x=>x.Id==source.Id);var remaining=anchor with{Sieve=p.RemainingDraft};
            if(MergeSafety.Norm(anchor.Sieve)!=MergeSafety.Norm(source.Sieve))throw new InvalidOperationException("Original script changed; stopped.");
            Say("Extracted rule verified. Saving the remaining conditions...");
            await EditExact(anchor,remaining,actual);
            expect=actual.Select(x=>x.Id==anchor.Id?remaining:x).ToArray();
            if(!MergeSafety.SameList(await Fresh(route),expect))throw new InvalidOperationException("Final split readback differs; restore using the saved backup.");
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=0;Say("Split verified. Two adjacent rules, original enabled state preserved; encrypted recovery available.");
        }catch(Exception ex){Say((recovery==null?"No split written. ":"Recovery saved; refresh before retrying. ")+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task RestoreSplit(){
        using var pick=new OpenFileDialog{Title="Select encrypted split recovery",Filter="Proton Companion split recovery (*.pcsplit)|*.pcsplit",InitialDirectory=SplitSafety.DirectoryPath};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        var b=SplitSafety.Load(pick.FileName);
        if(MessageBox.Show(this,"Restore the original combined definition and disable the extracted rule if it exists? No filter will be deleted. Unrelated edits make recovery stop.","Confirm split recovery",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        mergeTransaction=true;web.Enabled=false;
        try{
            var actual=await Fresh(b.AccountRoute);
            if(!SplitSafety.TryRecover(b,actual,out var extra,out var reason))throw new InvalidOperationException(reason);
            var source=b.Original.Single(x=>x.Id==b.Plan.SourceId);var current=actual.Single(x=>x.Id==source.Id);var restored=source with{Order=current.Order};
            if(!MergeSafety.Same(current,restored)){await EditExact(current,restored,actual);var expected=actual.Select(x=>x.Id==current.Id?restored:x).ToArray();actual=await Fresh(b.AccountRoute);if(!MergeSafety.SameList(actual,expected))throw new InvalidOperationException("Original recovery not verified; extracted state unchanged.");}
            if(extra!=null&&actual.Single(x=>x.Id==extra.Id).Enabled){await ToggleExact(actual.Single(x=>x.Id==extra.Id),actual);var expected=actual.Select(x=>x.Id==extra.Id?x with{Enabled=false}:x).ToArray();actual=await Fresh(b.AccountRoute);if(!MergeSafety.SameList(actual,expected))throw new InvalidOperationException("Extracted disable not verified.");}
            if(!MergeSafety.SameList(CleanupSafety.Renumber(actual.Where(x=>b.Original.Any(y=>y.Id==x.Id))),b.Original))throw new InvalidOperationException("Original state differs; manual review needed.");
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=0;Say("Original split source restored; any extracted rule is disabled, not deleted.");
        }finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
    async Task BranchProof(string name){
        // Read-only, count-only receipt. Stage a remaining definition and discard; no Save, Add or toggles.
        string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","branch-proof-receipt.json");
        mergeTransaction=true;web.Enabled=false;
        try{
            for(int i=0;i<60;i++){
                if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")&&(await Read<Result>(Scripts.FilterList,"filters")).Ok)break;
                if(i==59)throw new InvalidOperationException("Settings not ready.");await Task.Delay(400);
            }
            var route=web.Source!.GetLeftPart(UriPartial.Path);var orig=await Fresh(route);
            var source=orig.SingleOrDefault(x=>x.Name==name)??throw new InvalidOperationException("Exact proof filter not found.");
            var rule=SieveMerge.Parse(source,out var why)??throw new InvalidOperationException(why);
            var parts=SieveMerge.Branches(rule);
            var p=SieveMerge.PlanSplit(orig,source.Id,[0],"Companion split proof "+Guid.NewGuid().ToString("N")[..8],out why)??throw new InvalidOperationException(why);
            await StageExact(source,source with{Sieve=p.RemainingDraft},orig);
            await Act(Scripts.CloseSieve);
            var discard=await WaitFor("""
(()=>{const ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(x=>x.getClientRects().length&&x.innerText.includes('Are you sure you want to close?')&&x.innerText.includes('discard'));const b=[...new Set(ds.flatMap(x=>[...x.querySelectorAll('button')]))].filter(x=>x.textContent.trim()==='Discard'&&!x.disabled&&x.getClientRects().length);if(b.length!==1)return {ok:false,error:'Discard confirmation unavailable'};b[0].click();return {ok:true};})()
""");
            if(!discard.Ok||!(await WaitFor(WriteScripts.Settled,35)).Ok)throw new InvalidOperationException("Discard not verified.");
            // Also prove the extracted rule is accepted by the actual Add Sieve editor, but never Save.
            await Act(CleanupScripts.OpenAdd);
            var named=await WaitFor(CleanupScripts.NameNew(p.NewName));if(!named.Ok)throw new InvalidOperationException("Could not name the extracted staging draft.");
            await Task.Delay(300);await Act(CleanupScripts.CodeNew(p.NewName,p.ExtractedDraft));await Task.Delay(500);await Act(CleanupScripts.SaveNew(p.NewName,false,p.ExtractedDraft));
            await Act("""
(()=>{const d=document.querySelector('.advanced-filter-modal');const b=d?[...d.querySelectorAll('button')].filter(x=>x.textContent.trim()==='Cancel'&&x.getClientRects().length&&!x.disabled):[];if(!d?.innerText.includes('Add Sieve filter')||b.length!==1)return {ok:false,error:'Add draft Cancel unavailable'};b[0].click();return {ok:true};})()
""");
            var newDiscard=await WaitFor("""
(()=>{const ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(x=>x.getClientRects().length&&x.innerText.includes('Are you sure you want to close?')&&x.innerText.includes('discard'));const b=[...new Set(ds.flatMap(x=>[...x.querySelectorAll('button')]))].filter(x=>x.textContent.trim()==='Discard'&&!x.disabled&&x.getClientRects().length);if(b.length!==1)return {ok:false,error:'Add draft discard confirmation unavailable'};b[0].click();return {ok:true};})()
""");
            if(!newDiscard.Ok||!(await WaitFor(WriteScripts.Settled,35)).Ok)throw new InvalidOperationException("Extracted draft discard not verified.");
            var current=await Fresh(route);bool exact=MergeSafety.SameList(current,orig);
            bool same=MergeSafety.SameList(current.OrderBy(x=>x.Id).Select(x=>x with{Order=0}).ToArray(),orig.OrderBy(x=>x.Id).Select(x=>x with{Order=0}).ToArray());
            if(!same)throw new InvalidOperationException("Original definitions differ after staging.");
            var report=SieveMerge.Review(current);
            File.WriteAllText(file,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,staged=true,extractedStaged=true,discarded=true,unchanged=exact,sameDefinitions=same,filters=current.Length,branches=parts.Length,parsed=report.Parsed,unsupported=report.Unsupported,missing=report.Missing,reasons=report.Reasons}));
            tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=0;
            Say($"Refreshed {current.Length} filters. Split draft staged and discarded; {parts.Length} alternatives recognized. No changes saved.");
        }catch(Exception ex){File.WriteAllText(file,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,staged=false,error=ex.Message}));Say("Branch proof stopped: "+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
}
