using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace ProtonCompanion;
internal record FilterEntry(string Id,string Name,bool Enabled,int Order,string? Sieve=null);
internal record FolderEntry(string Name,string? Path);
internal record LabelEntry(string Name,string? Color);
internal record Result(bool Ok,string? Error,FilterEntry[]? Filters,FolderEntry[]? Folders,LabelEntry[]? Labels);
internal record Capture(bool Ok,string? Error,string? Value);
internal static class MailRules {
    public static bool IsProton(Uri u)=>u.Scheme=="https"&&(u.Host=="account.proton.me"||u.Host=="mail.proton.me"||u.Host=="proton.me"||u.Host=="verify.proton.me");
    public static bool IsSettings(Uri u,string page)=>u.Scheme=="https"&&u.Host=="account.proton.me"&&Regex.IsMatch(u.AbsolutePath,"^/(?:u/[0-9]+/)?mail/"+Regex.Escape(page)+"/?$",RegexOptions.CultureInvariant);
    public static string[] Analyze(IEnumerable<FilterEntry> all){
        var list=all.ToArray();
        var findings=new List<string>();
        foreach(var group in list.Where(f=>!string.IsNullOrWhiteSpace(f.Sieve)).GroupBy(f=>(f.Enabled,f.Sieve!.Replace("\r\n","\n").Trim())).Where(g=>g.Count()>1)){
            findings.Add("Review exact-script duplicates (same enabled state): "+string.Join(" | ",group.Select(f=>$"#{f.Order} {f.Name}"))+". Confirm ordering and side effects; no automatic merge.");
        }
        foreach(var group in list.GroupBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
            findings.Add("Repeated name (not proof of duplicate behavior): "+string.Join(" | ",group.Select(f=>$"#{f.Order} {f.Name}")));
        int missing=list.Count(f=>f.Sieve==null);
        if(missing>0)findings.Add($"{missing} filter definition(s) not read; analysis incomplete.");
        if(findings.Count==0)findings.Add("No exact-script duplicates found. See Merge review for conservative adjacent same-action candidates; other semantic overlaps are not yet analyzed.");
        return findings.ToArray();
    }
    public static void Tests(){
        void Check(bool x,string name){if(!x)throw new Exception(name);}
        Check(IsSettings(new("https://account.proton.me/u/0/mail/filters"),"filters"),"settings route");
        Check(IsSettings(new("https://account.proton.me/u/2/mail/folders-labels"),"folders-labels"),"folder route");
        Check(!IsSettings(new("https://account.proton.me.evil.test/u/0/mail/filters"),"filters"),"host boundary");
        Check(!IsSettings(new("https://mail.proton.me/u/0/inbox"),"filters"),"mail boundary");
        Check(!IsProton(new("http://account.proton.me")),"https only");
        var list=new[]{new FilterEntry("1","One",true,1,"if true { keep; }"),new FilterEntry("2","Two",true,2,"if true { keep; }"),new FilterEntry("3","Three",false,3,"if true { keep; }"),new FilterEntry("4","Four",true,4)};
        var findings=Analyze(list);Check(findings.Length==2&&findings[0].Contains("One")&&findings[0].Contains("Two")&&!findings[0].Contains("Three"),"exact duplicates only, enabled states separate");
        Check(findings[1].Contains("1 filter"),"incomplete evidence");
        Check(Analyze(new[]{new FilterEntry("a","One",true,1,"keep;"),new FilterEntry("b","One",true,2,"discard;")})[0].StartsWith("Repeated name"),"same name not equivalent");
        Console.WriteLine("8 route and analyzer checks passed.");
    }
}
internal static class Scripts {
    // Only visible settings widgets. No network calls, session/cookie access, message reads or storage.
    public const string FilterList = """
(()=>{
 const tables=[...document.querySelectorAll('table')].filter(t=>t.querySelector('caption')?.textContent.trim()==='Filters');
 if(tables.length!==1)return {ok:false,error:'Expected one English Filters table. Navigate to the official filters settings and wait for it to load.'};
 const rows=[...tables[0].querySelectorAll('tbody tr')].filter(r=>r.getClientRects().length);
 const filters=[];
 for (const r of rows) {
   const cells=r.cells, n=cells[1]?.querySelector('div[title]'), toggle=cells[1]?.querySelector('input[type=checkbox][id^="item-"]');
   if(!n||!toggle||!n.title||!toggle.id)return {ok:false,error:'A filter row could not be identified. No partial inventory published.'};
   filters.push({id:toggle.id,name:n.title,enabled:toggle.checked,order:filters.length+1});
 }
 if(new Set(filters.map(f=>f.id)).size!==filters.length)return {ok:false,error:'Duplicate row identifiers; refresh required.'};
 return {ok:true,filters};
})()
""";
    public const string FolderList = """
(()=>{
 const labels=[...document.querySelectorAll('[data-testid="folders/labels:item-type:label"]')].filter(r=>r.getClientRects().length);
 const folders=[...document.querySelectorAll('.treeview-item-name span[title]')].filter(r=>r.getClientRects().length);
 if(!labels.length&&!folders.length)return {ok:false,error:'No verified folder or label widgets. Expand collapsed folders and wait for the official settings to load.'};
 const lr=[];
 for(const row of labels){const n=row.querySelector('[data-testid="folders/labels:item-name"]');if(!n?.title)return {ok:false,error:'Label name unavailable'};lr.push({name:n.title,color:row.querySelector('svg')?.style.fill||null});}
 const fr=folders.map(n=>{const parent=n.parentElement?.closest('[title]');return {name:n.title,path:parent?.title||null};});
 return {ok:true,folders:fr,labels:lr};
})()
""";
    public static string OpenMenu(FilterEntry f)=>"""
(()=>{
 const q=__FILTER__;
 const t=[...document.querySelectorAll('table')].filter(x=>x.querySelector('caption')?.textContent.trim()==='Filters');
 if(t.length!==1||document.querySelector('[role=dialog]'))return {ok:false,error:'Unexpected settings state'};
 const rows=[...t[0].querySelectorAll('tbody tr')];
 const row=rows.find(r=>r.cells[1]?.querySelector('input[type=checkbox][id^="item-"]')?.id===q.id);
 if(!row||row.cells[1].querySelector('div[title]')?.title!==q.name)return {ok:false,error:'Filter list changed; refresh first'};
 const norm=s=>(s||'').replace(/[\u201c\u201d]/g,'"');
 const controls=[...row.cells[2].querySelectorAll('button')].filter(b=>b.getClientRects().length&&!b.disabled);
 const direct=controls.filter(b=>norm(b.getAttribute('aria-label')||b.title)==='Edit Sieve filter "'+q.name+'"');
 if(direct.length===1){direct[0].click();return {ok:true,value:'direct'};}
 const dropdown=controls.filter(b=>[b.getAttribute('aria-label'),b.title,b.getAttribute('aria-description')].some(v=>v==='Open actions dropdown'));
 if(dropdown.length===1){dropdown[0].click();return {ok:true,value:'dropdown'};}
 return {ok:false,error:'No unique recognized Sieve or actions button'};


})()
""".Replace("__FILTER__",JsonSerializer.Serialize(new {id=f.Id,name=f.Name}));
    public static string OpenSieve(FilterEntry f)=>"""
(()=>{
 const name=__NAME__;
 const target='Edit Sieve filter "'+name+'"';
 const norm=s=>(s||'').replace(/[\u201c\u201d]/g,'"');
 const options=[...document.querySelectorAll('button,[role=menuitem]')].filter(b=>b.getClientRects().length&&!b.closest('tr')&&norm(b.getAttribute('aria-label')||b.title)===target&&!b.disabled);
 if(options.length!==1)return {ok:false,error:'Exact Edit Sieve action not found; no other action selected'};
 options[0].click();return {ok:true};
})()
""".Replace("__NAME__",JsonSerializer.Serialize(f.Name));
    public const string ReadSieve = """
(()=>{
 const dialog=[...document.querySelectorAll('.advanced-filter-modal,[role=dialog]')].filter(d=>d.getClientRects().length&&d.innerText.includes('Edit Sieve filter')&&d.querySelector('.CodeMirror'));
 const d=dialog.find(x=>x.classList.contains('advanced-filter-modal'))||dialog[0];
 const cm=d?.querySelector('.CodeMirror');
 if(!d||!cm?.CodeMirror?.getValue)return {ok:false,error:'Sieve editor is not ready or not recognized'};
 const value=cm.CodeMirror.getValue();
 return typeof value==='string'&&value.length<250000?{ok:true,value}:{ok:false,error:'Invalid or oversized editor value'};
})()
""";
    public const string CloseSieve = """
(()=>{
 const d=[...document.querySelectorAll('.advanced-filter-modal,[role=dialog]')].find(x=>x.getClientRects().length&&x.innerText.includes('Edit Sieve filter')&&x.querySelector('.CodeMirror'));
 const b=d?[...d.querySelectorAll('button')].filter(x=>x.textContent.trim()==='Cancel'&&!x.disabled&&x.getClientRects().length):[];
 if(b.length!==1)return {ok:false,error:'Cancel not found; close editor manually without saving'};
 b[0].click();return {ok:true};
})()
""";
}
internal sealed partial class MainForm:Form {
    readonly WebView2 web=new(){Dock=DockStyle.Fill};
    readonly ContentTabs tabs=new(){Dock=DockStyle.Fill};
    readonly TabPage inventory=new("Mail inventory"), connection=new("Proton connection");
    readonly ContentTabs inventoryTabs=new(){Dock=DockStyle.Fill};
    readonly DataGridView filters=Grid("Order","Filter","State","Definition");
    readonly DataGridView folders=Grid("Folder","Path (if exposed)");
    readonly DataGridView labels=Grid("Label","Color (if exposed)");
    readonly DataGridView merges=Grid("Suggested filter","Original rules","Positions","Status");
    readonly TextBox mergeDetails=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10)};
    readonly Label mergeSummary=new(){Dock=DockStyle.Top,Height=46,Padding=new Padding(10,8,0,0),Text="Read all definitions to review consolidation candidates."};
    bool definitionsVerified=false;
    bool foldersRead=false;
    DateTimeOffset? capturedAt;
    MergeReview? mergeReview;
    readonly TextBox findings=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,WordWrap=true};
    readonly TextBox details=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Font=new Font("Consolas",10)};
    readonly Label status=new(){AutoSize=false,Dock=DockStyle.Bottom,Height=42,Padding=new Padding(12,10,6,0),Text="Not connected. Open Proton connection to sign in."};
    readonly Label summary=new(){Dock=DockStyle.Top,Height=56,Padding=new Padding(12,10,0,0),Text="No inventory captured yet."};
    readonly FlowLayoutPanel commands=new(){Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(10,8,10,8)};
    readonly JsonSerializerOptions json=new(){PropertyNameCaseInsensitive=true};
    List<FilterEntry> data=[];
    FolderEntry[] folderData=[];LabelEntry[] labelData=[];
    bool busy=false,initialized=false,closing=false;
    string accountSlot="0";
    static DataGridView Grid(params string[] cols){
        var g=new DataGridView{Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,MultiSelect=false,BackgroundColor=Color.FromArgb(35,35,42),BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,RowTemplate={Height=36},AccessibleName=string.Join(", ",cols)};
        foreach(var name in cols)g.Columns.Add(name,name);
        g.DefaultCellStyle.BackColor=Color.FromArgb(45,45,55);g.DefaultCellStyle.ForeColor=Color.White;g.DefaultCellStyle.SelectionBackColor=Color.FromArgb(82,52,150);g.DefaultCellStyle.SelectionForeColor=Color.White;g.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(54,52,66);g.ColumnHeadersDefaultCellStyle.ForeColor=Color.White;g.GridColor=Color.FromArgb(73,70,83);
        return g;
    }
    public MainForm(bool fixture=false,bool liveProof=false,bool stageProof=false,bool cleanupProof=false,string[]? manualProof=null,string? branchProof=null){
        Text="Proton Companion · Mail";Size=new(1180,790);MinimumSize=new(940,640);StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Segoe UI",10);BackColor=Color.FromArgb(31,30,39);ForeColor=Color.White;
        var h=CreateHeader();
        Controls.Add(tabs);Controls.Add(status);Controls.Add(h);
        tabs.TabPages.Add(inventory);tabs.TabPages.Add(connection);inventory.BackColor=BackColor;connection.BackColor=BackColor;inventory.ForeColor=ForeColor;connection.ForeColor=ForeColor;
        inventory.Controls.Add(inventoryTabs);inventory.Controls.Add(summary);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new(1100,420),SplitterDistance=510};
        ConfigureSplit(split,0.48);split.Panel1.Controls.Add(filters);split.Panel1.Controls.Add(Section("Filter rules • select a row to inspect"));split.Panel2.Controls.Add(details);split.Panel2.Controls.Add(Section("Sieve definition • read-only"));
        var filterPanel=new Panel{Dock=DockStyle.Fill};filterPanel.Controls.Add(split);AddFilterActions(filterPanel);AddTab("Filters",filterPanel);AddTab("Folders",folders);AddTab("Labels",labels);AddTab("Analysis",findings);
        var mergePanel=new Panel{Dock=DockStyle.Fill};
        var mergeSplit=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new(1100,420),SplitterDistance=510};
        ConfigureSplit(mergeSplit,0.48);mergeSplit.Panel1.Controls.Add(merges);mergeSplit.Panel1.Controls.Add(Section("Merge candidates"));mergeSplit.Panel2.Controls.Add(mergeDetails);mergeSplit.Panel2.Controls.Add(Section("Proposed rule • review before saving"));mergePanel.Controls.Add(mergeSplit);mergePanel.Controls.Add(mergeSummary);AddTab("Merge review",mergePanel);AddMergeActions(mergePanel);
        merges.SelectionChanged+=(s,e)=>{if(merges.SelectedRows.Count!=1||merges.SelectedRows[0].Tag is not MergeCandidate m){mergeDetails.Clear();return;}mergeDetails.Text=(NameConflict(m)?"NAME ALREADY IN USE. Select the existing rule in Filters and use Add to selected..., or use Choose filters... and a unique name. This draft cannot be saved.\r\n\r\n":"")+(m.NormalizeToTarget?"BEHAVIOR CHANGE: selected source rules will use the target actions and spam handling.\r\n"+DescribeBehaviorChanges(m)+"\r\n\r\n":"")+"PROPOSED MERGE - review and confirm before saving."+Environment.NewLine+"Keep position "+m.Members.First().Order+"; review the selected rules and any intervening priority. Original rules remain unchanged."+Environment.NewLine+Environment.NewLine+(m.PriorityRisk?"PRIORITY CHANGE: enabled intervening rules: "+string.Join(", ",m.CrossingNames??[])+Environment.NewLine+Environment.NewLine:"")+string.Join(Environment.NewLine,m.Members.Select(f=>$"#{f.Order} {f.Name}"))+Environment.NewLine+Environment.NewLine+m.Draft;};
        filters.SelectionChanged+=(s,e)=>{details.Text=filters.SelectedRows.Count==1&&filters.SelectedRows[0].Tag is FilterEntry row?row.Sieve??"Definition not captured. Refresh filters to read it.":"";};
        connection.Controls.Add(web);connection.Controls.Add(commands);
        Button Add(string text,Func<Task> action){var b=new Button{Text=text,AutoSize=true,MinimumSize=new(120,38),FlatStyle=FlatStyle.Flat,BackColor=Color.FromArgb(64,49,105),ForeColor=Color.White};b.FlatAppearance.BorderColor=Color.FromArgb(108,86,160);b.Click+=async(s,e)=>await Guard(action);commands.Controls.Add(b);return b;}
        Add("Open filters",()=>Navigate("filters"));Add("Open folders / labels",()=>Navigate("folders-labels"));
        Add("Read current settings",CaptureCurrent);Add("Refresh filter definitions",RefreshFilters);Add("View inventory",()=>{tabs.SelectedTab=inventory;return Task.CompletedTask;});
        FormClosing+=(s,e)=>closing=true;
        ConfigurePresentation();
        if(!fixture) Shown+=async(s,e)=>{tabs.SelectedTab=connection;await Guard(Initialize);if(liveProof&&initialized)await Guard(LiveProof);if(stageProof&&initialized)await Guard(StageProof);if(cleanupProof&&initialized)await Guard(CleanupProof);if(manualProof!=null&&initialized)await Guard(()=>ManualProof(manualProof));if(branchProof!=null&&initialized)await Guard(()=>BranchProof(branchProof));if(initialized&&!liveProof&&!stageProof&&!cleanupProof&&manualProof==null&&branchProof==null)await Guard(RefreshAtStartup);};
        else {definitionsVerified=true;capturedAt=DateTimeOffset.Now;foldersRead=true;data=[new("fixture-a","Example: bills",true,1,"require \"fileinto\"; if anyof(true,false) { fileinto \"Example\"; }"),new("fixture-b","Example: invoices",true,2,"require \"fileinto\"; if anyof(true,false) { fileinto \"Example\"; }")];folderData=[new("Receipts","Receipts")];labelData=[new("Example",null)];UpdateInventory();Say("Preview data only · no Proton account connected.");}
    }
    void AddTab(string name,Control c){var p=new TabPage(name){BackColor=BackColor,ForeColor=ForeColor};p.Controls.Add(c);inventoryTabs.TabPages.Add(p);}
    void Say(string s){status.Text=s;status.AccessibleDescription=s;}
    async Task Guard(Func<Task> action){
        if(busy)return;busy=true;RefreshMergeButtons();foreach(Control c in commands.Controls)c.Enabled=false;
        try{await action();}catch(Exception ex){Say("Stopped: "+ex.Message);}finally{busy=false;if(!closing)foreach(Control c in commands.Controls)c.Enabled=true;RefreshMergeButtons();}
    }
    async Task Initialize(){
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","BrowserProfile");
        var env=await CoreWebView2Environment.CreateAsync(null,path);
        await web.EnsureCoreWebView2Async(env);
        web.CoreWebView2.Settings.AreDevToolsEnabled=false;web.CoreWebView2.Settings.IsPasswordAutosaveEnabled=false;web.CoreWebView2.Settings.IsGeneralAutofillEnabled=false;
        web.CoreWebView2.NavigationStarting+=(s,e)=>{if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out var u)||!MailRules.IsProton(u)){e.Cancel=true;Say("Blocked navigation outside approved Proton sites.");}};
        web.CoreWebView2.NewWindowRequested+=(s,e)=>{e.Handled=true;if(Uri.TryCreate(e.Uri,UriKind.Absolute,out var u)&&MailRules.IsProton(u))web.CoreWebView2.Navigate(e.Uri);};
        web.CoreWebView2.PermissionRequested+=(s,e)=>{e.State=CoreWebView2PermissionState.Deny;};
        web.CoreWebView2.NavigationCompleted+=(s,e)=>{if(!e.IsSuccess){Say("Proton page failed to load; no inventory captured.");return;}if(web.Source!=null&&web.Source.Host=="account.proton.me"){var m=Regex.Match(web.Source.AbsolutePath,"^/u/([0-9]+)/");if(m.Success){
            var slot=m.Groups[1].Value;
            if(slot!=accountSlot&&(capturedRoute!=null||foldersRead)){definitionsVerified=false;capturedRoute=null;capturedAt=null;data=[];folderData=[];labelData=[];foldersRead=false;UpdateInventory();}
            accountSlot=slot;
        }}Say("Proton page loaded. Sign in privately if requested; then open filters or folders and read settings.");};
        initialized=true;await Navigate("filters");
    }
    Task Navigate(string page){
        if(!initialized)throw new InvalidOperationException("Connection is not ready.");
        tabs.SelectedTab=connection;web.CoreWebView2.Navigate($"https://account.proton.me/u/{accountSlot}/mail/{page}");Say("Opening official Proton Mail settings...");return Task.CompletedTask;
    }
    async Task<T> Read<T>(string js,string page){
        if(!initialized||web.Source==null||!MailRules.IsSettings(web.Source,page))throw new InvalidOperationException("Open the matching Proton Mail settings page first. Nothing read.");
        if(transactionRoute!=null)ConfirmRoute();string raw=await web.CoreWebView2.ExecuteScriptAsync(js);if(transactionRoute!=null)ConfirmRoute();
        if(web.Source==null||!MailRules.IsSettings(web.Source,page))throw new InvalidOperationException("Page changed; data discarded.");
        return JsonSerializer.Deserialize<T>(raw,json)??throw new InvalidOperationException("Proton returned no recognizable settings data.");
    }
    async Task CaptureCurrent(){
        if(web.Source==null)throw new InvalidOperationException("Open Proton settings first.");
        if(MailRules.IsSettings(web.Source,"filters")){
            await RefreshFilters();return;
        }else if(MailRules.IsSettings(web.Source,"folders-labels")){
            var r=await Read<Result>(Scripts.FolderList,"folders-labels");if(!r.Ok)throw new Exception(r.Error);
            folderData=r.Folders??[];labelData=r.Labels??[];foldersRead=true;Say($"Read {folderData.Length} visible folders and {labelData.Length} labels. Expand nested folders and read again for additional visible rows.");
        }else throw new InvalidOperationException("Only official filters and folders/labels settings may be read.");
        UpdateInventory();tabs.SelectedTab=inventory;
    }
    async Task<Capture> WaitFor(string script,int tries=25){
        Capture r=new(false,"Unavailable",null);
        for(int i=0;i<tries&&!closing;i++){r=await Read<Capture>(script,"filters");if(r.Ok)return r;await Task.Delay(200);}
        return r;
    }
    async Task CaptureDefinitions(){
        if(web.Source==null||!MailRules.IsSettings(web.Source,"filters"))throw new InvalidOperationException("Open Filters on the connection tab first.");
        var baseline=await Read<Result>(Scripts.FilterList,"filters");
        if(!baseline.Ok)throw new Exception(baseline.Error);
        definitionsVerified=false;capturedAt=null;capturedRoute=null;data=[];UpdateInventory();
        var scanned=(baseline.Filters??[]).ToArray();
        for(int i=0;i<scanned.Length&&!closing;i++){
            var f=scanned[i];Say($"Reading filter definition {i+1} of {scanned.Length}. Do not edit the Proton window during the scan.");
            var menu=await Read<Capture>(Scripts.OpenMenu(f),"filters");if(!menu.Ok)throw new Exception(menu.Error);
            if(menu.Value!="direct"){var edit=await WaitFor(Scripts.OpenSieve(f));if(!edit.Ok)throw new Exception(edit.Error);}
            var code=await WaitFor(Scripts.ReadSieve);
            var close=await Read<Capture>(Scripts.CloseSieve,"filters");
            if(!close.Ok)throw new Exception(close.Error);
            if(!code.Ok)throw new Exception(code.Error);
            scanned[i]=f with {Sieve=code.Value};
            await Task.Delay(150);
        }
        var after=await Read<Result>(Scripts.FilterList,"filters");
        if(!after.Ok||!(after.Filters??[]).Select(x=>(x.Id,x.Name,x.Enabled,x.Order)).SequenceEqual(scanned.Select(x=>(x.Id,x.Name,x.Enabled,x.Order)))||closing||scanned.Any(x=>x.Sieve==null)){data.Clear();UpdateInventory();throw new Exception("Filter list changed during scan. Results discarded.");}
        data=scanned.ToList();capturedRoute=web.Source!.GetLeftPart(UriPartial.Path);capturedAt=DateTimeOffset.Now;definitionsVerified=true;UpdateInventory();tabs.SelectedTab=inventory;Say($"Read {data.Count} filter definitions. No filter was saved or applied.");
    }
    void UpdateInventory(){
        filters.Rows.Clear();foreach(var f in data){int idx=filters.Rows.Add(f.Order,f.Name,f.Enabled?"Enabled":"Disabled",f.Sieve!=null?"Captured":"Not read");filters.Rows[idx].Tag=f;}
        folders.Rows.Clear();foreach(var f in folderData)folders.Rows.Add(f.Name,f.Path??"Not exposed");
        labels.Rows.Clear();foreach(var l in labelData)labels.Rows.Add(l.Name,l.Color??"Not exposed");
        findings.Text=definitionsVerified?string.Join(Environment.NewLine+Environment.NewLine,MailRules.Analyze(data)):"Refresh filters to analyze captured definitions." ;
        merges.Rows.Clear();mergeDetails.Clear();
        if(definitionsVerified){
            mergeReview=SieveMerge.Review(data);
            foreach(var raw in mergeReview.Candidates){
                var m=raw;var conflict=data.Where(x=>!m.Members.Any(y=>y.Id==x.Id)&&x.Name.Trim().Equals(m.Name.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
                if(conflict.Length==1&&m.Enabled){var target=SieveMerge.SelectTarget(data,conflict[0].Id,m.Members.Select(x=>x.Id),out _);if(target!=null)m=target;}
                var idx=merges.Rows.Add(m.Name,m.Members.Length,$"{m.Members.Min(x=>x.Order)}-{m.Members.Max(x=>x.Order)}",NameConflict(m)?"Name in use — select target":m.TargetId!=null?"Append to existing":m.Enabled?"Enabled draft":"Disabled draft");merges.Rows[idx].Tag=m;
            }
            mergeSummary.Text=$"Draft candidates: {mergeReview.Candidates.Length} | {mergeReview.Parsed} recognized | {mergeReview.Unsupported} unsupported | {mergeReview.Missing} missing. Select a compatible enabled group to merge.";
            if(merges.Rows.Count==0)mergeDetails.Text="No adjacent, compatible rules in the supported subset. "+string.Join("; ",mergeReview.Reasons.Select(x=>$"{x.Value} {x.Key}"))+".";
        }else{mergeReview=null;mergeSummary.Text="Read all filter definitions and verify the unchanged filter order before previewing merges.";}
        RefreshMergeButtons();UpdateSummary();
    }
    async Task LiveProof(){
        // Explicit test mode uses the already-authenticated dedicated profile and reads settings only.
        // The receipt stores counts, never filter names, values, IDs, or credentials.
        for(int i=0;i<40;i++){
            if(closing)return;
            if(web.Source!=null&&MailRules.IsSettings(web.Source,"filters")){
                var ready=await Read<Result>(Scripts.FilterList,"filters");
                if(ready.Ok)break;
            }
            if(i==39)throw new Exception("Authentication or settings page not ready; manual sign-in required.");
            await Task.Delay(400);
        }
        await CaptureDefinitions();
        await Navigate("folders-labels");
        for(int i=0;i<40;i++){
            if(closing)return;
            if(web.Source!=null&&MailRules.IsSettings(web.Source,"folders-labels")){
                var ready=await Read<Result>(Scripts.FolderList,"folders-labels");
                if(ready.Ok){await CaptureCurrent();break;}
            }
            if(i==39)throw new Exception("Folders and labels not ready.");
            await Task.Delay(400);
        }
        var review=SieveMerge.Review(data);
        var receipt=new {utc=DateTimeOffset.UtcNow,filters=data.Count,definitions=data.Count(x=>x.Sieve!=null),visibleFolders=folderData.Length,labels=labelData.Length,parsed=review.Parsed,missing=review.Missing,unsupported=review.Unsupported,reasons=review.Reasons,candidates=review.Candidates.Select(c=>new {members=c.Members.Length,newsletter=c.Name.Equals("Newsletter",StringComparison.OrdinalIgnoreCase),first=c.Members.First().Order,last=c.Members.Last().Order,enabled=c.Enabled}).ToArray()};
        var dst=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ProtonCompanion","merge-proof-receipt.json");
        File.WriteAllText(dst,JsonSerializer.Serialize(receipt));
        Say($"Verified {receipt.filters} filters, {receipt.definitions} definitions, {receipt.visibleFolders} visible folders and {receipt.labels} labels; no changes saved.");inventoryTabs.SelectedIndex=4;
        tabs.SelectedTab=inventory;
    }
    public void BranchUiSmoke(){filters.ClearSelection();filters.CurrentCell=filters.Rows[0].Cells[0];filters.Rows[0].Selected=true;ChooseSplit(smoke:true);}
    public bool SmokeCheck()=>filters.Rows.Count==2&&folders.Rows.Count==1&&labels.Rows.Count==1&&findings.Text.Contains("exact-script duplicates")&&merges.Rows.Count==1;
}
internal static class Program {
    [STAThread] static void Main(string[] args){
        if(args.Length==2&&args[0]=="--verify-merge-backup"){var backup=MergeSafety.Load(args[1]);Console.WriteLine($"Verified encrypted merge backup: {backup.Original.Length} definitions, {backup.Candidate.Members.Length} members.");return;}
        if(args.Contains("--self-test")){MailRules.Tests();SieveMerge.Tests();SieveMerge.BranchTests();MergeSafety.Tests();SplitSafety.Tests();CleanupSafety.Tests();return;}
        ApplicationConfiguration.Initialize();
        if(args.Length==2&&args[0]=="--visual-proof"){using var f=new MainForm(true);f.Show();Application.DoEvents();f.VisualProof(args[1]);f.Close();return;}
        if(args.Contains("--ui-smoke")){using var f=new MainForm(true);f.Show();Application.DoEvents();if(!f.SmokeCheck())throw new Exception("Smoke checks failed");f.BranchUiSmoke();Console.WriteLine("Synthetic inventory and split dialog presentation passed.");f.Close();return;}
        Application.Run(new MainForm(liveProof:args.Contains("--live-proof"),stageProof:args.Contains("--stage-proof"),cleanupProof:args.Contains("--cleanup-proof"),manualProof:args.Contains("--manual-proof")?args.SkipWhile(x=>x!="--manual-proof").Skip(1).ToArray():null,branchProof:args.Contains("--branch-proof")?args.SkipWhile(x=>x!="--branch-proof").Skip(1).FirstOrDefault():null));
    }
}
