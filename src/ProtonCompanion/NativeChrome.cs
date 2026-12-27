using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProtonCompanion;

// Paint only the documented scrollbar geometry; the original Windows control
// continues to handle accessibility, keyboard, wheel, clicks and dragging.
internal sealed class ScrollbarChrome : NativeWindow, IDisposable {
    readonly Control control;
    readonly Func<(Color Track,Color Thumb,Color Ink,bool Contrast)> colors;
    readonly bool standalone;
    bool painting;
    const uint Invisible=0x8000, Offscreen=0x10000, Unavailable=1;
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)] struct BarInfo {
        public uint cbSize;public Rect rc;public int line,thumbTop,thumbBottom,reserved;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=6)]public uint[] state;
    }
    [DllImport("user32.dll")]static extern bool GetScrollBarInfo(IntPtr hwnd,int id,ref BarInfo info);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")]static extern IntPtr GetWindowDC(IntPtr hwnd);
    [DllImport("user32.dll")]static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    public ScrollbarChrome(Control c,Func<(Color,Color,Color,bool)> getColors){
        control=c;standalone=c is ScrollBar;colors=getColors;
        c.HandleCreated+=HandleReady;c.HandleDestroyed+=HandleGone;c.Disposed+=Disposed;
        if(c.IsHandleCreated)AssignHandle(c.Handle);
    }
    void HandleReady(object? sender,EventArgs e){if(Handle==IntPtr.Zero)AssignHandle(control.Handle);}
    void HandleGone(object? sender,EventArgs e){if(Handle!=IntPtr.Zero)ReleaseHandle();}
    void Disposed(object? sender,EventArgs e)=>Dispose();
    public void Dispose(){
        control.HandleCreated-=HandleReady;control.HandleDestroyed-=HandleGone;control.Disposed-=Disposed;
        if(Handle!=IntPtr.Zero)ReleaseHandle();
    }
    public void Refresh(){if(Handle!=IntPtr.Zero)Draw();}
    protected override void WndProc(ref Message m){
        int message=m.Msg;IntPtr print=m.WParam;
        base.WndProc(ref m);
        // WM_PRINT uses its supplied HDC; normal non-client paint uses the actual window DC.
        if(message==0x317&&print!=IntPtr.Zero)Draw(print);
        else if(message is 0x85 or 0x86 or 0x0F or 0x114 or 0x115 or 0x20A or 0x20E or 0xA1 or 0xA0 or 0xA2 or 0x100 or 0x201 or 0x202 or 0x7 or 0x8 or 0x47 || standalone&&message==0x200)Draw();
    }
    void Draw(IntPtr supplied=default){
        if(painting||Handle==IntPtr.Zero||control.IsDisposed||!control.Visible)return;
        var (track,thumb,ink,contrast)=colors();if(contrast)return;
        if(!GetWindowRect(Handle,out var win))return;
        IntPtr dc=supplied!=IntPtr.Zero?supplied:GetWindowDC(Handle);if(dc==IntPtr.Zero)return;
        painting=true;
        try{
            using var g=Graphics.FromHdc(dc);
            if(standalone)DrawBar(g,unchecked((int)0xfffffffc),control is VScrollBar,win,track,thumb,ink);
            else{DrawBar(g,unchecked((int)0xfffffffb),true,win,track,thumb,ink);DrawBar(g,unchecked((int)0xfffffffa),false,win,track,thumb,ink);DrawCorner(g,win,track);}
        }catch(ExternalException){/* keep native rendering if this paint surface is unavailable */}
        finally{painting=false;if(supplied==IntPtr.Zero)ReleaseDC(Handle,dc);}
    }
    void DrawCorner(Graphics g,Rect win,Color track){
        var v=new BarInfo{cbSize=(uint)Marshal.SizeOf<BarInfo>(),state=new uint[6]};
        var h=new BarInfo{cbSize=v.cbSize,state=new uint[6]};
        if(!GetScrollBarInfo(Handle,unchecked((int)0xfffffffb),ref v)||!GetScrollBarInfo(Handle,unchecked((int)0xfffffffa),ref h))return;
        if(((v.state[0]|h.state[0])&(Invisible|Offscreen))!=0)return;
        var r=Rectangle.FromLTRB(v.rc.L-win.L,h.rc.T-win.T,v.rc.R-win.L,h.rc.B-win.T);
        if(r.Width<=0||r.Height<=0||r.Left<0||r.Top<0||r.Right>win.R-win.L||r.Bottom>win.B-win.T)return;
        using var b=new SolidBrush(track);g.FillRectangle(b,r);
    }
    void DrawBar(Graphics g,int id,bool vertical,Rect win,Color track,Color thumb,Color ink){
        var info=new BarInfo{cbSize=(uint)Marshal.SizeOf<BarInfo>(),state=new uint[6]};
        if(!GetScrollBarInfo(Handle,id,ref info)||(info.state[0]&(Invisible|Offscreen))!=0)return;
        var r=Rectangle.FromLTRB(info.rc.L-win.L,info.rc.T-win.T,info.rc.R-win.L,info.rc.B-win.T);
        if(r.Width<=0||r.Height<=0||r.Left<0||r.Top<0||r.Right>win.R-win.L||r.Bottom>win.B-win.T)return;
        int length=vertical?r.Height:r.Width,button=Math.Clamp(info.line,0,length/2);
        using var background=new SolidBrush(track);using var thumbBrush=new SolidBrush(thumb);
        using var arrowPen=new Pen(ink,1.6f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        g.SmoothingMode=SmoothingMode.AntiAlias;g.FillRectangle(background,r);
        int a=Math.Clamp(info.thumbTop,button,length-button),b=Math.Clamp(info.thumbBottom,a,length-button);
        if((info.state[3]&(Invisible|Offscreen|Unavailable))==0&&b>a){
            var tr=vertical?new Rectangle(r.X+3,r.Y+a,r.Width-6,b-a):new Rectangle(r.X+a,r.Y+3,b-a,r.Height-6);
            if(tr.Width>0&&tr.Height>0){
                int radius=Math.Min(4,Math.Min(tr.Width,tr.Height)/2);
                using var path=new GraphicsPath();
                if(radius>0){int d=2*radius;path.AddArc(tr.Left,tr.Top,d,d,180,90);path.AddArc(tr.Right-d,tr.Top,d,d,270,90);path.AddArc(tr.Right-d,tr.Bottom-d,d,d,0,90);path.AddArc(tr.Left,tr.Bottom-d,d,d,90,90);path.CloseFigure();g.FillPath(thumbBrush,path);}
                else g.FillRectangle(thumbBrush,tr);
            }
        }
        if(button>=8){
            float x=r.Left+r.Width/2f,y=r.Top+r.Height/2f;
            float k=Math.Min(3,Math.Min(button,r.Width<r.Height?r.Width:r.Height)/4f);
            if(vertical){
                float y1=r.Top+button/2f,y2=r.Bottom-button/2f;
                g.DrawLines(arrowPen,new PointF[]{new(x-k,y1+1),new(x,y1-k+1),new(x+k,y1+1)});
                g.DrawLines(arrowPen,new PointF[]{new(x-k,y2-1),new(x,y2+k-1),new(x+k,y2-1)});
            }else{
                float x1=r.Left+button/2f,x2=r.Right-button/2f;
                g.DrawLines(arrowPen,new PointF[]{new(x1+1,y-k),new(x1-k+1,y),new(x1+1,y+k)});
                g.DrawLines(arrowPen,new PointF[]{new(x2-1,y-k),new(x2+k-1,y),new(x2-1,y+k)});
            }
        }
    }
}

internal sealed class AppearancePicker : Button {
    static readonly string[] Modes=["System","Light","Dark"];
    readonly ContextMenuStrip menu=new(){ShowImageMargin=false,ShowCheckMargin=true};
    int selectedIndex;
    public event EventHandler? SelectedIndexChanged;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)] public int SelectedIndex {
        get=>selectedIndex;
        set{if(value<0||value>=Modes.Length)throw new ArgumentOutOfRangeException(nameof(value));if(selectedIndex==value)return;selectedIndex=value;UpdateLabel();SelectedIndexChanged?.Invoke(this,EventArgs.Empty);}
    }
    public AppearancePicker(){
        AccessibleName="Appearance";AccessibleRole=AccessibleRole.ButtonMenu;
        AutoSize=false;Size=new(118,36);UpdateLabel();
        for(int i=0;i<Modes.Length;i++){int index=i;var item=new ToolStripMenuItem(Modes[i]);item.Click+=(s,e)=>SelectedIndex=index;menu.Items.Add(item);}
        Click+=(s,e)=>OpenMenu();Disposed+=(s,e)=>menu.Dispose();
    }
    void UpdateLabel(){Text=Modes[selectedIndex]+"  \u25be";AccessibleDescription="Current appearance: "+Modes[selectedIndex]+". Open to choose appearance.";}
    void OpenMenu(){for(int i=0;i<menu.Items.Count;i++)((ToolStripMenuItem)menu.Items[i]).Checked=i==selectedIndex;menu.Show(this,new Point(0,Height));}
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData){
        if(keyData is Keys.Down or (Keys.Alt|Keys.Down)){OpenMenu();return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }
    public void ProofMenu(string path,int chosen){
        OpenMenu();Application.DoEvents();
        using(var bitmap=new Bitmap(menu.Width,menu.Height)){
            menu.DrawToBitmap(bitmap,new Rectangle(0,0,menu.Width,menu.Height));bitmap.Save(path);
        }
        ((ToolStripMenuItem)menu.Items[chosen]).PerformClick();menu.Close();
        if(SelectedIndex!=chosen)throw new Exception("Appearance menu selection failed.");
    }
    public void SetColors(Color surface,Color selected,Color text,Color border,bool contrast){
        menu.BackColor=surface;menu.ForeColor=text;
        menu.Renderer=contrast?new ToolStripSystemRenderer():new PickerRenderer(new MenuColors(surface,selected,border),text){RoundedEdges=false};
        foreach(ToolStripItem item in menu.Items){item.BackColor=surface;item.ForeColor=text;}
    }
    sealed class PickerRenderer(ProfessionalColorTable colors,Color ink):ToolStripProfessionalRenderer(colors) {
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e){
            var r=e.ImageRectangle;float x=r.Left+r.Width/2f,y=r.Top+r.Height/2f;
            using var pen=new Pen(ink,1.8f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen,new PointF[]{new(x-4,y),new(x-1,y+3),new(x+5,y-4)});
        }
    }
    sealed class MenuColors(Color bg,Color selected,Color border):ProfessionalColorTable {
        public override Color ToolStripDropDownBackground=>bg;
        public override Color ImageMarginGradientBegin=>bg;
        public override Color ImageMarginGradientMiddle=>bg;
        public override Color ImageMarginGradientEnd=>bg;
        public override Color MenuItemSelected=>selected;
        public override Color MenuItemSelectedGradientBegin=>selected;
        public override Color MenuItemSelectedGradientEnd=>selected;
        public override Color MenuItemBorder=>border;
        public override Color MenuBorder=>border;
        public override Color CheckBackground=>selected;
        public override Color CheckSelectedBackground=>selected;
        public override Color CheckPressedBackground=>selected;
    }
}

internal sealed partial class MainForm {
    [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    readonly Dictionary<Control,ScrollbarChrome> scrollChrome=[];
    static int ColorRef(Color c)=>c.R|(c.G<<8)|(c.B<<16);
    void StyleNativeFrame(Form form){
        form.Icon=CompanionIcon;
        void Update(){
            if(!form.IsHandleCreated||!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
            int dark=(!highContrast&&ReferenceEquals(palette,Dark))?1:0;
            int caption=highContrast?-1:ColorRef(palette.Canvas);
            int foreground=highContrast?-1:ColorRef(palette.Text);
            DwmSetWindowAttribute(form.Handle,20,ref dark,4);
            DwmSetWindowAttribute(form.Handle,35,ref caption,4);
            DwmSetWindowAttribute(form.Handle,36,ref foreground,4);
        }
        if(!frameForms.Contains(form)){frameForms.Add(form);form.HandleCreated+=(s,e)=>Update();form.Disposed+=(s,e)=>frameForms.Remove(form);}
        Update();
    }
    [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]struct ScrollInfo{public uint size,mask;public int min,max;public uint page;public int pos,tracking;}
    [DllImport("user32.dll")]static extern bool GetScrollInfo(IntPtr hwnd,int bar,ref ScrollInfo data);
    static ScrollInfo ScrollPosition(Control c,int bar){
        var i=new ScrollInfo{size=(uint)Marshal.SizeOf<ScrollInfo>(),mask=0x17};
        GetScrollInfo(c.Handle,bar,ref i);return i;
    }
    void CheckNativeScroll(){
        var before=ScrollPosition(details,1);
        SendMessage(details.Handle,0x115,(IntPtr)3,IntPtr.Zero);Application.DoEvents();
        var after=ScrollPosition(details,1);
        if(after.pos<=before.pos)throw new Exception("Native vertical page scroll did not advance.");
        SendMessage(details.Handle,0x115,(IntPtr)6,IntPtr.Zero);
        var horizontal=ScrollPosition(details,0);
        SendMessage(details.Handle,0x114,(IntPtr)3,IntPtr.Zero);Application.DoEvents();
        var right=ScrollPosition(details,0);
        if(right.pos<=horizontal.pos)throw new Exception("Native horizontal page scroll did not advance.");
        SendMessage(details.Handle,0x114,(IntPtr)6,IntPtr.Zero);
        Console.WriteLine($"Native scroll verified: vertical {before.pos}->{after.pos}, horizontal {horizontal.pos}->{right.pos}; control {details.Bounds}, parent {details.Parent!.ClientRectangle}.");
    }
    readonly HashSet<Form> frameForms=[];
    static readonly Icon CompanionIcon=LoadCompanionIcon();
    static Icon LoadCompanionIcon(){using var stream=typeof(MainForm).Assembly.GetManifestResourceStream("ProtonCompanion.AppIcon.ico")??throw new InvalidOperationException("Missing companion icon.");using var icon=new Icon(stream);return (Icon)icon.Clone();}
    void StyleScrollbar(Control c){
        if(c is not (TextBoxBase or ListBox or ScrollBar))return;
        if(c is TextBoxBase box&&!box.Multiline)return;
        if(!scrollChrome.TryGetValue(c,out var chrome)){
            chrome=new ScrollbarChrome(c,()=> (palette.Surface,palette.Muted,palette.Text,highContrast));
            scrollChrome.Add(c,chrome);c.Disposed+=(s,e)=>scrollChrome.Remove(c);
        }
        chrome.Refresh();
    }
}
