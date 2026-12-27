using System.Text.Json;
using System.Windows.Forms;

namespace ProtonCompanion;
internal sealed partial class MainForm {
    readonly Button manualMerge=new(){Text="Choose filters...",AutoSize=true,MinimumSize=new(125,36),Enabled=false};
    void ShowManualCandidate(MergeCandidate m){
        var idx=merges.Rows.Add(m.Name,m.Members.Length,string.Join(", ",m.Members.Select(x=>x.Order)),m.PriorityRisk?"Manual - review priority":"Manual draft");
        merges.Rows[idx].Tag=m;merges.ClearSelection();merges.CurrentCell=merges.Rows[idx].Cells[0];merges.Rows[idx].Selected=true;
        inventoryTabs.SelectedIndex=4;tabs.SelectedTab=inventory;RefreshMergeButtons();
        Say("Manual draft only. Review its full contents and approve separately before merging.");
    }
    void ChooseManualMerge(){
        if(!definitionsVerified||busy)return;
        using var d=new Form{Text="Choose filters to merge",Width=570,Height=600,MinimumSize=new(430,420),StartPosition=FormStartPosition.CenterParent,Font=Font};
        var intro=new Label{Dock=DockStyle.Top,Height=50,Padding=new Padding(12,8,12,0),Text="Check the enabled rules you want to combine. Compatible actions and guards are required; skipped rules may affect priority."};
        var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false};
        foreach(var item in data.OrderBy(x=>x.Order))list.Items.Add($"{item.Order}. {item.Name} ({(item.Enabled?"Enabled":"Disabled")})");
        var bottom=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=1,Padding=new Padding(12,8,12,8)};
        var namelabel=new Label{Text="Combined filter name (optional; leave blank for suggestion)",AutoSize=true};
        var name=new TextBox{Dock=DockStyle.Top,PlaceholderText="Suggested from original names"};
        var warning=new Label{Dock=DockStyle.Top,AutoSize=true,MaximumSize=new(500,0),ForeColor=Color.DarkOrange,Text="Select at least two filters to see a draft."};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
        var preview=new Button{Text="Preview selected",AutoSize=true,Enabled=false};var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel,AutoSize=true};
        actions.Controls.Add(preview);actions.Controls.Add(cancel);bottom.Controls.Add(namelabel);bottom.Controls.Add(name);bottom.Controls.Add(warning);bottom.Controls.Add(actions);
        d.Controls.Add(list);d.Controls.Add(bottom);d.Controls.Add(intro);d.AcceptButton=preview;d.CancelButton=cancel;
        var ordered=data.OrderBy(x=>x.Order).ToArray();
        MergeCandidate? result=null;
        void CheckSelection(){
            var selection=list.CheckedIndices.Cast<int>().Select(i=>ordered[i].Id);
            result=SieveMerge.Select(ordered,selection,name.Text,out var reason);
            preview.Enabled=result!=null;
            warning.Text=result==null?reason:result.PriorityRisk?"Compatible actions. Review required: moving later conditions past "+result.CrossingNames!.Length+" enabled intervening rule(s) may change priority.":$"Compatible: {result.Members.Length} rules can be combined at position {result.Members[0].Order}.";
        }
        list.ItemCheck+=(s,e)=>d.BeginInvoke(new Action(CheckSelection));name.TextChanged+=(s,e)=>CheckSelection();
        preview.Click+=(s,e)=>{CheckSelection();if(result!=null)d.DialogResult=DialogResult.OK;};
        StyleDialog(d);if(d.ShowDialog(this)==DialogResult.OK&&result!=null)ShowManualCandidate(result);
    }
    async Task ManualProof(string[] names){
        // Named, read-only staging proof. No Save or toggle actions are called.
        var receipt=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","manual-proof-receipt.json");
        mergeTransaction=true;web.Enabled=false;
        try{
            for(int i=0;i<60;i++){
                if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")){var r=await Read<Result>(Scripts.FilterList,"filters");if(r.Ok)break;}
                if(i==59)throw new InvalidOperationException("Signed-in filters not ready.");await Task.Delay(400);
            }
            var original=await Fresh(web.Source!.GetLeftPart(UriPartial.Path));
            var selected=original.Where(x=>names.Contains(x.Name,StringComparer.Ordinal)).ToArray();
            if(selected.Length!=names.Length)throw new InvalidOperationException("Did not find the exact named proof filters.");
            var m=SieveMerge.Select(original,selected.Select(x=>x.Id),null,out var reason)??throw new InvalidOperationException(reason);
            var b=new MergeBackup(transactionRoute!,original,m,DateTimeOffset.UtcNow);MergeSafety.Validate(b);
            await StageExact(m.Members[0],MergeSafety.Target(b,false)[m.Members[0].Order-1],original);
            await Act(Scripts.CloseSieve);
            var close=await WaitFor("""
(()=>{const ds=[...document.querySelectorAll('[role=dialog],dialog,.modal-two')].filter(x=>x.getClientRects().length&&x.innerText.includes('Are you sure you want to close?')&&x.innerText.includes('discard'));const b=[...new Set(ds.flatMap(x=>[...x.querySelectorAll('button')]))].filter(x=>x.textContent.trim()==='Discard'&&!x.disabled&&x.getClientRects().length);if(b.length!==1)return {ok:false,error:'Discard confirmation unavailable'};b[0].click();return {ok:true};})()
""");
            if(!close.Ok||!(await WaitFor(WriteScripts.Settled,35)).Ok)throw new InvalidOperationException("Discard unverified.");
            var verified=await Fresh(b.AccountRoute);
            // Allow a different order only in reporting; never present an outdated candidate.
            var unchanged=MergeSafety.SameList(verified,original);
            var sameDefinitions=MergeSafety.SameList(verified.OrderBy(x=>x.Id).Select(x=>x with{Order=0}).ToArray(),original.OrderBy(x=>x.Id).Select(x=>x with{Order=0}).ToArray());
            if(!sameDefinitions)throw new InvalidOperationException("Actual names, states or definitions differ; stopped.");
            var current=SieveMerge.Select(verified,m.Members.Select(x=>x.Id),m.Name,out reason)??throw new InvalidOperationException(reason);
            File.WriteAllText(receipt,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,staged=true,discarded=true,unchanged,sameDefinitions,filters=verified.Length,members=current.Members.Length,priorityRisk=current.PriorityRisk,crossed=current.CrossingNames?.Length??0,positions=current.Members.Select(x=>x.Order).ToArray()}));
            ShowManualCandidate(current);Say("Manual merge staging and discard verified; no rules saved. Review the selected draft.");
        }catch(Exception ex){File.WriteAllText(receipt,JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,verified=false,error=ex.Message}));Say("Manual proof stopped: "+ex.Message);}
        finally{transactionRoute=null;mergeTransaction=false;web.Enabled=true;}
    }
}
