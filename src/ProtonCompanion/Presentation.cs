using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ProtonCompanion;

internal sealed class ContentTabs:TabControl {
    protected override void WndProc(ref Message m){
        const int TCM_ADJUSTRECT=0x1328;
        if(m.Msg==TCM_ADJUSTRECT){m.Result=(IntPtr)1;return;}
        base.WndProc(ref m);
    }
}

// Presentation-only palette. Proton's official settings remain untouched in WebView2.
internal sealed partial class MainForm {
    sealed record Palette(Color Canvas, Color Surface, Color Raised, Color Text, Color Muted, Color Line, Color Accent, Color OnAccent, Color Selected, Color Good, Color Warning);
    static Color C(int rgb)=>Color.FromArgb(255,(rgb>>16)&255,(rgb>>8)&255,rgb&255);
    static readonly Palette Dark=new(C(0x18151f),C(0x24202e),C(0x302a3c),C(0xf5f2fb),C(0xc4bbd2),C(0x51475f),C(0x7250c9),Color.White,C(0x4a386d),C(0xa9e6ba),C(0xffd49b));
    static readonly Palette Light=new(C(0xf5f2f9),Color.White,C(0xeee8f6),C(0x272032),C(0x625971),C(0xd4cadd),C(0x6943c5),Color.White,C(0xe9dfff),C(0x176638),C(0x854b00));
    static Palette Contrast=>new(SystemColors.Window,SystemColors.Window,SystemColors.Control,SystemColors.WindowText,SystemColors.WindowText,SystemColors.WindowText,SystemColors.Highlight,SystemColors.HighlightText,SystemColors.Highlight,SystemColors.WindowText,SystemColors.WindowText);
    Palette palette=Dark;
    bool highContrast;
    AppearancePicker? themeChoice;
    Label? folderHint,labelHint;
    static Label Section(string text)=>new(){Text=text,Dock=DockStyle.Top,Height=34,Padding=new(12,8,8,0),Font=new("Segoe UI Semibold",10),Tag="section"};
    Panel CreateHeader(){
        var p=new Panel{Dock=DockStyle.Top,Height=88,Padding=new(18,8,18,8)};
        var title=new Label{Text="Proton Companion",Font=new("Segoe UI Semibold",22),Dock=DockStyle.Top,Height=36};
        var caption=new Label{Text="MAIL  /  Manage and understand your filters",Font=new("Segoe UI",10),Dock=DockStyle.Top,Height=23,Tag="muted"};
        var titleArea=new Panel{Dock=DockStyle.Fill};titleArea.Controls.Add(caption);titleArea.Controls.Add(title);
        themeChoice=new AppearancePicker{Width=118};
        var right=new FlowLayoutPanel{Dock=DockStyle.Right,Width=144,Padding=new(4,4,4,0),FlowDirection=FlowDirection.TopDown,WrapContents=false};
        right.Controls.Add(new Label{Text="Appearance",AutoSize=true,Tag="muted"});right.Controls.Add(themeChoice);
        p.Controls.Add(titleArea);p.Controls.Add(right);
        themeChoice.SelectedIndexChanged+=(s,e)=>ApplyPalette();
        return p;
    }
    static bool SystemDark(){
        try{return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",0) is int x&&x==0;}catch{return true;}
    }
    void ConfigurePresentation(){
        Padding=new(12,0,12,0);
        status.Height=45;status.Padding=new(12,9,8,4);status.Tag="status";status.AccessibleName="Operation status";
        summary.Height=54;summary.Padding=new(13,8,10,4);summary.Tag="summary";summary.Font=new("Segoe UI Semibold",10);
        mergeSummary.Height=54;mergeSummary.Tag="muted";
        tabs.AccessibleName="Main navigation";inventoryTabs.AccessibleName="Mail inventory sections";
        ConfigureNavigation(tabs,40);ConfigureNavigation(inventoryTabs,40);
        filters.Columns[0].FillWeight=13;filters.Columns[0].MinimumWidth=64;
        filters.Columns[1].FillWeight=53;filters.Columns[2].FillWeight=18;filters.Columns[2].MinimumWidth=112;filters.Columns[3].FillWeight=22;filters.Columns[3].MinimumWidth=94;
        merges.Columns[0].FillWeight=45;merges.Columns[0].HeaderText="Filter";merges.Columns[1].FillWeight=18;merges.Columns[1].HeaderText="Rules";merges.Columns[2].FillWeight=19;merges.Columns[3].FillWeight=38;merges.Columns[1].MinimumWidth=62;merges.Columns[2].MinimumWidth=82;merges.Columns[3].MinimumWidth=110;
        filters.CellFormatting+=(s,e)=>{
            if(e.RowIndex<0||e.ColumnIndex!=2)return;
            bool enabled=Equals(e.Value,"Enabled");
            e.CellStyle.ForeColor=enabled?palette.Good:palette.Muted;e.Value=enabled?"● Enabled":"○ Disabled";e.FormattingApplied=true;
        };
        // Keep unknown folder/label inventory distinct from verified empty.
        folderHint=Section("Folders have not been read. Open Folders / labels in Proton connection, then Read current settings.");
        labelHint=Section("Labels have not been read. Open Folders / labels in Proton connection, then Read current settings.");
        folders.Parent!.Controls.Add(folderHint);folderHint.BringToFront();
        labels.Parent!.Controls.Add(labelHint);labelHint.BringToFront();
        refreshFilters.Tag="primary";applyMerge.Tag="primary";cleanupMerge.Tag="caution";
        foreach(Control c in commands.Controls)if(c is Button b&&b.Text=="Refresh filter definitions")b.Tag="primary";
        details.AccessibleName="Sieve definition, read-only";mergeDetails.AccessibleName="Proposed merge, read-only";findings.AccessibleName="Analysis results";
        ApplyPalette();UpdateSummary();
    }
    static void ConfigureSplit(SplitContainer split,double ratio){
        split.Panel1MinSize=300;split.Panel2MinSize=240;
        split.Resize+=(s,e)=>{
            int available=split.ClientSize.Width-split.SplitterWidth;
            if(available>=split.Panel1MinSize+split.Panel2MinSize)
                split.SplitterDistance=Math.Clamp((int)(available*ratio),split.Panel1MinSize,available-split.Panel2MinSize);
        };
    }
    void UpdateSummary(){
        string read=definitionsVerified
            ? $"{data.Count} filters · {data.Count(f=>f.Enabled)} enabled · {data.Count(f=>f.Sieve!=null)} definitions"
            :"Filters not verified · Refresh filters to read the current list";
        string meta=foldersRead?$"{folderData.Length} visible {(folderData.Length==1?"folder":"folders")} · {labelData.Length} {(labelData.Length==1?"label":"labels")}":"Folders and labels not read";
        summary.Text=read+"\r\n"+(definitionsVerified&&capturedAt.HasValue?$"Checked {capturedAt:MMM d, h:mm tt}  |  ":"")+meta;
        if(folderHint!=null)folderHint.Text=foldersRead?$"{folderData.Length} visible folders · expand nested folders in Proton and read again as needed":"Folders not read · open Folders / labels in Proton connection and read current settings";
        if(labelHint!=null)labelHint.Text=foldersRead?$"{labelData.Length} labels captured":"Labels not read · open Folders / labels in Proton connection and read current settings";
    }
    void ApplyPalette(){
        highContrast=SystemInformation.HighContrast;
        palette=highContrast?Contrast:(themeChoice?.SelectedIndex==2||(themeChoice?.SelectedIndex==0&&SystemDark())?Dark:Light);
        StyleTree(this);UpdateNavigation();
        foreach(var form in frameForms.Where(f=>f!=this&&!f.IsDisposed).ToArray())StyleTree(form);
        themeChoice?.SetColors(palette.Raised,palette.Selected,palette.Text,palette.Line,highContrast);
        filters.Invalidate();merges.Invalidate();tabs.Invalidate();inventoryTabs.Invalidate();
    }
    readonly List<(TabControl Tabs,Button[] Buttons)> navigation=[];
    void ConfigureNavigation(TabControl tc,int height){
        // The content host keeps SelectedTab/SelectedIndex semantics; visible buttons provide navigation.
        tc.Appearance=TabAppearance.FlatButtons;tc.SizeMode=TabSizeMode.Fixed;tc.ItemSize=new(1,1);
        tc.TabStop=false;tc.Padding=new(0,0);
        var parent=tc.Parent!;
        var nav=new FlowLayoutPanel{Dock=DockStyle.Top,Height=height+8,Padding=new(4,3,4,3),WrapContents=false};
        var buttons=tc.TabPages.Cast<TabPage>().Select((page,i)=>{
            var b=new Button{Text=page.Text,AutoSize=true,Tag="nav",AccessibleName=page.Text,MinimumSize=new(90,36)};
            b.Click+=(s,e)=>tc.SelectedIndex=i;nav.Controls.Add(b);return b;
        }).ToArray();
        navigation.Add((tc,buttons));
        parent.Controls.Add(nav);
        // Place navigation immediately before the content, below previously docked heading/summary.
        parent.Controls.SetChildIndex(nav,parent.Controls.GetChildIndex(tc)+1);
        tc.SelectedIndexChanged+=(s,e)=>UpdateNavigation();
    }
    void UpdateNavigation(){
        foreach(var (tc,bs) in navigation)
        for(int i=0;i<bs.Length;i++){
            var b=bs[i];bool on=i==tc.SelectedIndex;
            b.BackColor=on?palette.Selected:palette.Canvas;
            b.ForeColor=on&&highContrast?SystemColors.HighlightText:palette.Text;
            b.FlatAppearance.BorderColor=on?palette.Accent:palette.Canvas;
            b.AccessibleDescription=on?"Selected section":"Open section";b.Invalidate();
        }
    }
    static GraphicsPath Rounded(Rectangle r,int radius){
        var path=new GraphicsPath();int d=Math.Min(radius*2,Math.Min(r.Width,r.Height));
        if(d<2){path.AddRectangle(r);return path;}
        path.AddArc(r.Left,r.Top,d,d,180,90);path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);path.AddArc(r.Left,r.Bottom-d,d,d,90,90);path.CloseFigure();return path;
    }
    void StyleDialog(Form d){
        if(d.AcceptButton is Button primary)primary.Tag="primary";
        StyleTree(d);
    }
    void StyleTree(Control root){
        if(root is Microsoft.Web.WebView2.WinForms.WebView2)return;
        root.BackColor=palette.Canvas;root.ForeColor=palette.Text;
        switch(root){
            case Form form:StyleNativeFrame(form);break;
            case Button b:
                b.UseVisualStyleBackColor=false;b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=1;
                bool primary=Equals(b.Tag,"primary"),caution=Equals(b.Tag,"caution");
                b.BackColor=primary?palette.Accent:palette.Raised;b.ForeColor=primary?palette.OnAccent:caution?palette.Warning:palette.Text;
                b.FlatAppearance.BorderColor=primary?palette.Accent:palette.Line;
                b.FlatAppearance.MouseOverBackColor=primary?palette.Accent:palette.Selected;
                b.FlatAppearance.MouseDownBackColor=palette.Selected;
                b.MinimumSize=new Size(Math.Max(84,b.MinimumSize.Width),Math.Max(36,b.MinimumSize.Height));
                b.Padding=new(9,3,9,3);b.Margin=new(4,3,4,3);
                // Native button focus, keyboard activation and UI Automation role retained.
                void RoundButton(){var old=b.Region;if(highContrast){b.Region=null;}else if(b.Width>2&&b.Height>2){using var path=Rounded(new Rectangle(0,0,b.Width,b.Height),7);b.Region=new Region(path);}old?.Dispose();}
                RoundButton();if(!styledButtons.Contains(b)){
                    styledButtons.Add(b);b.Resize+=(s,e)=>RoundButton();b.Disposed+=(s,e)=>styledButtons.Remove(b);
                    b.Paint+=(s,e)=>{
                        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
                        bool hover=b.Enabled&&b.ClientRectangle.Contains(b.PointToClient(Cursor.Position));
                        bool on=b.Enabled&&Equals(b.Tag,"nav")&&b.AccessibleDescription=="Selected section";
                        bool isPrimary=Equals(b.Tag,"primary");
                        Color fill=!b.Enabled?palette.Surface:hover&&!isPrimary?palette.Selected:b.BackColor;
                        Color ink=b.Enabled?b.ForeColor:palette.Muted;
                        Color edge=!b.Enabled?palette.Line:on?palette.Accent:Equals(b.Tag,"nav")?fill:b.FlatAppearance.BorderColor;
                        using var path=Rounded(Rectangle.Inflate(b.ClientRectangle,-1,-1),highContrast?0:6);
                        using var brush=new SolidBrush(fill);using var pen=new Pen(edge);
                        e.Graphics.FillPath(brush,path);e.Graphics.DrawPath(pen,path);
                        TextRenderer.DrawText(e.Graphics,b.Text,b.Font,Rectangle.Inflate(b.ClientRectangle,-5,-3),ink,
                            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
                        if(b.Focused)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(b.ClientRectangle,-4,-4),ink,fill);
                    };
                    b.MouseEnter+=(s,e)=>b.Invalidate();b.MouseLeave+=(s,e)=>b.Invalidate();b.EnabledChanged+=(s,e)=>b.Invalidate();
                }
                break;
            case DataGridView g:
                g.BackgroundColor=palette.Surface;g.BorderStyle=BorderStyle.None;g.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;g.GridColor=palette.Line;
                g.EnableHeadersVisualStyles=false;g.ColumnHeadersBorderStyle=DataGridViewHeaderBorderStyle.None;g.ColumnHeadersHeight=36;
                g.ColumnHeadersDefaultCellStyle=new(){BackColor=palette.Raised,ForeColor=palette.Text,Font=new("Segoe UI Semibold",10),Padding=new(4,2,4,2),SelectionBackColor=palette.Raised,SelectionForeColor=palette.Text};
                g.DefaultCellStyle=new(){BackColor=palette.Surface,ForeColor=palette.Text,SelectionBackColor=palette.Selected,SelectionForeColor=highContrast?SystemColors.HighlightText:palette.Text,Padding=new(4,2,4,2)};
                g.AlternatingRowsDefaultCellStyle.BackColor=palette.Surface;g.RowTemplate.Height=38;
                foreach(DataGridViewColumn col in g.Columns)col.SortMode=DataGridViewColumnSortMode.NotSortable;foreach(DataGridViewRow row in g.Rows)row.Height=38;
                break;
            case TextBox t:t.BackColor=palette.Surface;t.ForeColor=palette.Text;t.BorderStyle=BorderStyle.FixedSingle;break;
            case CheckedListBox l:l.BackColor=palette.Surface;l.ForeColor=palette.Text;l.BorderStyle=BorderStyle.FixedSingle;break;
            case ComboBox cb:cb.BackColor=palette.Raised;cb.ForeColor=palette.Text;cb.FlatStyle=FlatStyle.Flat;break;
            case Label l:
                if(Equals(l.Tag,"section")||Equals(l.Tag,"status")||Equals(l.Tag,"summary"))l.BackColor=palette.Surface;
                if(Equals(l.Tag,"muted")||Equals(l.Tag,"status"))l.ForeColor=palette.Muted;
                break;
            case TabPage tp:tp.Padding=new(5);break;
            case SplitContainer sp:sp.SplitterWidth=9;sp.BackColor=palette.Canvas;break;
            case FlowLayoutPanel fl:fl.BackColor=palette.Canvas;break;
        }
        StyleScrollbar(root);
        foreach(Control child in root.Controls)StyleTree(child);
    }
    readonly HashSet<Button> styledButtons=[];
    // Synthetic data only, never initializes the Proton browser.
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    public void VisualProof(string dir){
        Directory.CreateDirectory(dir);
        void Capture(string name){
            Application.DoEvents();using var b=new Bitmap(Width,Height);using var g=Graphics.FromImage(b);var dc=g.GetHdc();try{if(!PrintWindow(Handle,dc,2))throw new Exception("Window capture failed.");}finally{g.ReleaseHdc(dc);}b.Save(Path.Combine(dir,name+".png"));
        }
        themeChoice!.SelectedIndex=2;tabs.SelectedTab=inventory;inventoryTabs.SelectedIndex=0;details.Text=string.Join(Environment.NewLine,Enumerable.Range(1,60).Select(i=>$"# Example rule {i:D2} - "+new string('x',100)));Capture("filters-dark");CheckNativeScroll();
        if(details.Parent!.Parent!.Bottom>details.Parent.Parent.Parent!.ClientSize.Height-45)throw new Exception("Filter action strip overlaps the content.");themeChoice.ProofMenu(Path.Combine(dir,"appearance-dark.png"),1);themeChoice.SelectedIndex=2;
        navigation.Single(x=>x.Tabs==inventoryTabs).Buttons[4].PerformClick();if(inventoryTabs.SelectedIndex!=4)throw new Exception("Navigation failed.");Capture("review-dark");
        themeChoice.SelectedIndex=1;Size=new(940,640);inventoryTabs.SelectedIndex=0;details.Text=string.Join(Environment.NewLine,Enumerable.Range(1,60).Select(i=>$"# Example rule {i:D2} - "+new string('x',100)));Capture("filters-light-compact");themeChoice.ProofMenu(Path.Combine(dir,"appearance-light.png"),2);themeChoice.SelectedIndex=1;
        inventoryTabs.SelectedIndex=4;Capture("review-light-compact");
        // Unknown, not zero. Keep fixture's original values untouched after checking.
        definitionsVerified=false;foldersRead=false;data=[];folderData=[];labelData=[];UpdateInventory();inventoryTabs.SelectedIndex=0;Capture("unverified");
        if(!summary.Text.Contains("Filters not verified")||!summary.Text.Contains("not read"))throw new Exception("Unknown inventory status not distinguished.");
        for(int i=0;i<45;i++)filters.Rows.Add(i+1,"Example "+i,"Enabled","Captured");
        themeChoice.SelectedIndex=2;Capture("grid-scroll-dark");
        filters.FirstDisplayedScrollingRowIndex=12;Application.DoEvents();
        if(filters.FirstDisplayedScrollingRowIndex!=12)throw new Exception("Grid scrolling failed.");
        Capture("grid-scroll-dark-after");
        Console.WriteLine("Synthetic presentation: dark, light, compact, and unverified states captured.");
    }
}
