using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Timer=System.Windows.Forms.Timer;

internal sealed partial class RelayStatus : ApplicationContext {
    const string Base="http://127.0.0.1:18791";
    const string Login="https://webvpn.hfut.edu.cn/http/77726476706e69737468656265737421a1a013d2746126022a5bc7fec802/auth/cas/login";
    const string Title="AI4S平台服务中转";
    static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
        UseProxy=false,AllowAutoRedirect=false,UseCookies=false
    }){Timeout=TimeSpan.FromSeconds(14),MaxResponseContentBufferSize=1024*1024};
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    sealed class LastCall {public int status{get;set;} public long at{get;set;} public bool login{get;set;}}
    sealed class Health {public string service{get;set;} public int pid{get;set;} public bool edge{get;set;} public int active{get;set;} public LastCall lastClient{get;set;}}
    sealed class Model {public string id{get;set;}}
    sealed class Catalog {public Model[] data{get;set;}}
    enum State { Starting, LocalDown, NoEdge, LoginNeeded, NeedsAuth, Unavailable, Ready }
    sealed class Report {
        public State state;
        public string summary,detail;
        public int count;
        public Report(State s,string label,string desc,int n=0){state=s; summary=label; detail=desc;count=n;}
        public bool Ready { get{return state==State.Ready;} }
        public bool Paired { get{return state==State.LoginNeeded||state==State.NeedsAuth||state==State.Unavailable||Ready;} }
    }
    static Report Parse(int code,string text){
        if(code==502&&text.Contains("WebVPN sign-in"))
            return new Report(State.LoginNeeded,"等待 WebVPN 登录","请在 Edge 中登录。若已登录，请检查学校访问权限。");
        if(code==401||code==403)
            return new Report(State.NeedsAuth,"中转已连接 · 待客户端验证","请在调用端填写学校 API Key。右键托盘图标即可复制接口地址。");
        if(code==503)return MissingEdge();
        if(code==200){
            try{
                var data=Json.Deserialize<Catalog>(text);
                var ids=new HashSet<string>();
                if(data!=null&&data.data!=null)foreach(var model in data.data)
                    if(model!=null&&!String.IsNullOrWhiteSpace(model.id))ids.Add(model.id);
                if(ids.Count>0)return new Report(State.Ready,"中转已连接","学校模型列表 API 可用，已读取 "+ids.Count+" 个模型。",ids.Count);
            }catch(Exception){}
            return new Report(State.Unavailable,"模型列表不可用","学校接口未返回有效模型列表，请检查账号权限。");
        }
        return new Report(State.Unavailable,"学校 API 暂不可用","模型列表检测失败（HTTP "+code+"），稍后自动重试。");
    }
    static Report MissingEdge(){return new Report(State.NoEdge,"等待 Edge 连接","首次使用时，请在 Edge 扩展管理页打开开发人员模式，再加载解压后的 edge 文件夹。");}
    static Report Down(){return new Report(State.LocalDown,"本机中转未启动","请确认已完整解压，并退出占用 18791 端口的旧中转，再点“重新连接”。");}
    static async Task<Health> HealthCheck(){
        using(var ct=new CancellationTokenSource(2000))
        try{
            using(var r=await Client.GetAsync(Base+"/healthz",ct.Token)){
                if(!r.IsSuccessStatusCode)return null;
                var data=Json.Deserialize<Health>(await r.Content.ReadAsStringAsync());
                return data!=null&&data.service=="hfut-ai4s-relay"?data:null;
            }
        }catch(Exception){return null;}
    }
    static async Task<Report> CatalogCheck(){
        try{
            using(var r=await Client.GetAsync(Base+"/v1/models")){
                return Parse((int)r.StatusCode,await r.Content.ReadAsStringAsync());
            }
        }catch(Exception){return new Report(State.Unavailable,"学校 API 无响应","请检查网络和 Edge 扩展，稍后自动重试。");}
    }
    bool needsAuth;
    long lastChecked;
    static Report ClientResult(LastCall call){
        if(call.login)return Parse(502,"WebVPN sign-in");
        string time=DateTimeOffset.FromUnixTimeMilliseconds(call.at).LocalDateTime.ToString("HH:mm:ss");
        if(call.status>=200&&call.status<300)
            return new Report(State.Ready,"上次 API 请求成功 · "+time,"上次带密钥的请求已成功返回。中转只转发调用端提供的密钥，不保存密钥。");
        if(call.status==401||call.status==403)
            return new Report(State.Unavailable,"上次请求未获授权","请在调用端检查学校 API Key 和模型权限。");
        return new Report(State.Unavailable,"上次请求失败 · HTTP "+call.status,"请检查网络及调用端的错误信息。");
    }
    [DllImport("user32.dll")]static extern bool DestroyIcon(IntPtr hIcon);
    static Icon Badge(Color color){
        using(var bmp=new Bitmap(48,48))
        using(var g=Graphics.FromImage(bmp))
        using(var source=new Icon(Path.Combine(Files,"hfut.ico"),48,48))
        using(var brush=new SolidBrush(color)){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.DrawIcon(source,new Rectangle(0,0,44,44));
            g.FillEllipse(Brushes.White,24,24,24,24);
            g.FillEllipse(brush,27,27,18,18);
            var h=bmp.GetHicon();
            try{return (Icon)Icon.FromHandle(h).Clone();}finally{DestroyIcon(h);}
        }
    }
    readonly NotifyIcon tray=new NotifyIcon();
    readonly Icon good=Badge(Color.FromArgb(0,191,123)),waiting=Badge(Color.Orange),bad=Badge(Color.FromArgb(225,72,62));
    readonly Timer timer=new Timer{Interval=500};
    readonly Form panel=new Form();
    readonly Label heading=new Label(),description=new Label(),foot=new Label();
    readonly HoverWindow hover=new HoverWindow();
    readonly TrayCard menuCard=new TrayCard(false);
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    bool loginOpened,firstRun;
    readonly EventWaitHandle request;
    bool busy,closing,connectRequested,checkRequested,showAfterLogin,showChecked;
    const int ProbeSeconds=10;
    DateTime next=DateTime.MinValue,fastUntil,edgeDeadline;
    Report current=new Report(State.Starting,"正在启动","正在检查本机中转和学校 API。");
    Button MakeButton(string name,int x,int w,bool primary,Action action){
        Button b=new Button{Text=name,Location=new Point(x,164),Size=new Size(w,36),FlatStyle=FlatStyle.Flat,
            BackColor=primary?Color.FromArgb(23,75,146):Color.White,ForeColor=primary?Color.White:Color.FromArgb(26,60,105)};
        b.FlatAppearance.BorderColor=primary?b.BackColor:Color.FromArgb(195,210,225);
        b.Click+=delegate{action();};
        panel.Controls.Add(b);
        return b;
    }
    void InitPanel(){
        panel.Text=Title;
        panel.Font=new Font("Microsoft YaHei UI",10f);
        panel.ClientSize=new Size(448,222);
        panel.BackColor=Color.White;panel.FormBorderStyle=FormBorderStyle.FixedDialog;
        panel.StartPosition=FormStartPosition.CenterScreen;panel.MaximizeBox=false;panel.MinimizeBox=false;
        panel.AutoScaleDimensions=new SizeF(96,96);panel.AutoScaleMode=AutoScaleMode.Dpi;
        heading.SetBounds(24,18,402,38);heading.Font=new Font("Microsoft YaHei UI",15,FontStyle.Bold);
        description.SetBounds(24,64,405,52);description.ForeColor=Color.FromArgb(30,49,72);
        foot.SetBounds(24,118,405,32);foot.ForeColor=Color.FromArgb(81,104,127);foot.Font=new Font("Microsoft YaHei UI",9);
        panel.Controls.AddRange(new Control[]{heading,description,foot});
        MakeButton("重新连接",24,104,false,Connect);
        MakeButton("立即检测",138,104,false,Check);
        var ok=MakeButton("确定",320,104,true,delegate{panel.Hide();});
        panel.AcceptButton=ok;panel.CancelButton=ok;
        panel.FormClosing+=delegate(object s,FormClosingEventArgs e){
            if(!closing&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;panel.Hide();}
        };
        panel.Deactivate+=delegate{panel.TopMost=false;};
    }
    void Present(){
        hover.Dismiss();
        panel.TopMost=true;
        panel.Show();panel.BringToFront();panel.Activate();
    }
    void Update(Report report){
        bool lost=current.Ready&&!report.Ready;
        current=report;
        string time=DateTime.Now.ToString("HH:mm:ss");
        var icon=report.Ready?good:(report.state==State.NeedsAuth||report.state==State.LoginNeeded||report.state==State.Starting?waiting:bad);
        if(tray.Icon!=icon)tray.Icon=icon;
        var color=icon==good?Color.FromArgb(19,118,94):icon==waiting?Color.FromArgb(201,133,32):Color.FromArgb(200,60,52);
        string api=report.Ready&&report.count>0?"模型列表 API 可用 · "+report.count+" 个模型":report.summary;
        string connection=report.Paired?"中转已连接":report.state==State.Starting?"正在连接":"中转未连接";
        string line=connection+"   ·   检测于 "+time;
        hover.Card.SetState(color,api,line);menuCard.SetState(color,api,line);
        panel.Icon=icon;
        heading.Text=report.summary;
        heading.ForeColor=report.Ready?Color.FromArgb(0,122,93):Color.FromArgb(33,65,110);
        description.Text=report.detail;
        foot.Text="检测于 "+time+"    ·    每 "+ProbeSeconds+" 秒自动检测";
        if(lost&&!showAfterLogin)tray.ShowBalloonTip(4000,Title,report.summary+"，右键托盘图标可重新连接。",ToolTipIcon.Warning);
    }
    void Connect(){connectRequested=true;next=DateTime.MinValue;}
    void Check(){checkRequested=true;next=DateTime.MinValue;}
    async Task RunCheck(){
        bool start=connectRequested, force=checkRequested;
        connectRequested=false;checkRequested=false;
        if(start){
            showAfterLogin=true;
            loginOpened=false;
            fastUntil=DateTime.UtcNow.AddMinutes(5);
            edgeDeadline=firstRun?DateTime.UtcNow:DateTime.UtcNow.AddSeconds(40);
            firstRun=false;
            Update(new Report(State.Starting,"正在连接","正在检查本机中转和学校 API。"));
        }
        if(force)showChecked=true;
        var h=await HealthCheck();
        if(start){
            if(h==null){
                StartNode();
                for(int i=0;i<12&&h==null;i++){await Task.Delay(300);h=await HealthCheck();}
            }
            if(h==null||worker==null||worker.HasExited||h.pid!=worker.Id){Update(Down());Present();showAfterLogin=false;return;}
            if(!h.edge && Process.GetProcessesByName("msedge").Length==0){
                OpenEdge(Login);loginOpened=true;
            }
        }
        if(h==null||worker==null||worker.HasExited||h.pid!=worker.Id) Update(Down());
        else if(!h.edge){needsAuth=false;Update(MissingEdge());}
        else {
            Report result=current;
            if(start||force||!current.Paired||current.state==State.LoginNeeded){
                result=await CatalogCheck();
                needsAuth=result.state==State.NeedsAuth;
                lastChecked=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }else if(h.lastClient!=null&&h.lastClient.at>lastChecked){
                result=ClientResult(h.lastClient);
                lastChecked=h.lastClient.at;
            }else if(!needsAuth){
                result=await CatalogCheck();
                needsAuth=result.state==State.NeedsAuth;
            }
            if(closing)return;
            Update(result);
            if(result.state==State.LoginNeeded && showAfterLogin && !loginOpened){
                OpenEdge(Login);loginOpened=true;
            }
        }
        if(showChecked||(showAfterLogin&&(current.Ready||current.state==State.NeedsAuth||current.state==State.LocalDown||
            (current.state==State.NoEdge&&DateTime.UtcNow>=edgeDeadline)||DateTime.UtcNow>=fastUntil))){
            if(current.Ready||current.state==State.NeedsAuth||current.state==State.LocalDown||DateTime.UtcNow>=fastUntil)showAfterLogin=false;
            if(current.state==State.NoEdge)edgeDeadline=DateTime.MaxValue;
            showChecked=false;Present();
        }
    }
    async void Tick(object sender,EventArgs e){
        if(menu.Visible)menuCard.RefreshTime();
        if(request.WaitOne(0))Connect();
        if(closing||busy||(!connectRequested&&!checkRequested&&DateTime.UtcNow<next))return;
        busy=true;
        var due=DateTime.UtcNow.AddSeconds(ProbeSeconds);
        try{await RunCheck();}
        catch(Exception ex){
            showAfterLogin=false;
            Update(new Report(State.LocalDown,"启动未完成","请检查 Edge 和本机服务。"+ex.Message));
            Present();
        }finally{
            busy=false;
            next=current.state==State.NoEdge&&showAfterLogin?DateTime.UtcNow.AddSeconds(2):
                due>DateTime.UtcNow?due:DateTime.UtcNow.AddSeconds(ProbeSeconds);
        }
    }
    async void ExitRelay(){
        if(closing||busy){tray.ShowBalloonTip(2500,Title,"正在检查，请稍后再试。",ToolTipIcon.Info);return;}
        busy=true;
        try{
            var h=await HealthCheck();
            if(h!=null){
                if(h.active!=0){MessageBox.Show("有请求正在处理，请稍后再试。",Title);return;}
            }
            closing=true;ExitThread();
        }finally{busy=false;}
    }
    RelayStatus(EventWaitHandle signal,bool monitor){
        request=signal;
        InitPanel();
        menu.ShowImageMargin=false;
        var cardHost=new ToolStripControlHost(menuCard){AutoSize=false,Size=menuCard.Size,Margin=Padding.Empty,Padding=Padding.Empty};
        menu.Items.Add(cardHost);menu.Items.Add(new ToolStripSeparator());
        menu.Opening+=delegate{hover.Dismiss();menuCard.RefreshTime();};
        menu.Items.Add("复制接口地址",null,delegate{
            try{Clipboard.SetText(Base+"/v1");tray.ShowBalloonTip(2000,Title,"接口地址已复制。",ToolTipIcon.Info);}
            catch{MessageBox.Show(Base+"/v1",Title);}
        });
        menu.Items.Add("打开扩展文件夹",null,delegate{Process.Start(new ProcessStartInfo(Extension){UseShellExecute=true});});
        menu.Items.Add("查看连接状态",null,delegate{Present();});
        menu.Items.Add("立即检测连接",null,delegate{Check();});
        menu.Items.Add("打开 WebVPN 登录页",null,delegate{
            try{hover.Dismiss();OpenEdge(Login);loginOpened=true;showAfterLogin=true;fastUntil=DateTime.UtcNow.AddMinutes(5);next=DateTime.MinValue;}
            catch(Exception ex){MessageBox.Show(ex.Message,Title);}
        });
        menu.Items.Add("重新连接中转",null,delegate{Connect();});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出并停止中转",null,delegate{ExitRelay();});
        tray.ContextMenuStrip=menu;
        tray.MouseMove+=delegate{if(!closing&&!menu.Visible&&Control.MouseButtons==MouseButtons.None)hover.Reveal();};
        tray.MouseDown+=delegate{hover.Dismiss();};
        tray.MouseClick+=delegate(object s,MouseEventArgs e){if(e.Button==MouseButtons.Left)Present();};
        Update(current);tray.Visible=true;
        timer.Tick+=Tick;
        if(!monitor)Connect();
        timer.Start();
    }
    protected override void ExitThreadCore(){
        closing=true;timer.Stop();tray.Visible=false;tray.Dispose();CloseNode();hover.Dispose();menu.Dispose();panel.Dispose();
        good.Dispose();waiting.Dispose();bad.Dispose();base.ExitThreadCore();
    }
    static int SelfTest(){
        if(!Parse(200,"{\"data\":[{\"id\":\"a\"}]}").Ready||Parse(200,"{}").Ready||
           Parse(200,"<html>").Ready||Parse(502,"Check WebVPN sign-in or routing").state!=State.LoginNeeded||
           Parse(403,"").Ready||Parse(503,"").Paired||Parse(200,"{\"data\":[]}").Ready||
           Parse(401,"").state!=State.NeedsAuth||ClientResult(new LastCall{status=401}).Ready||
           !ClientResult(new LastCall{status=200}).Ready||ClientResult(new LastCall{status=502,login=true}).state!=State.LoginNeeded)return 1;
        using(var sig=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var ui=new RelayStatus(sig,true)){
            ui.timer.Stop();
            foreach(State s in Enum.GetValues(typeof(State))){
                var r=new Report(s,"测试","检测",4);ui.Update(r);
                if(ui.hover.Card.AccessibleDescription!=ui.menuCard.AccessibleDescription)return 2;
            }
            ui.Update(Parse(200,"{\"data\":[{\"id\":\"one\"},{\"id\":\"two\"},{\"id\":\"three\"},{\"id\":\"four\"}]}"));
            using(var bitmap=new Bitmap(ui.hover.Card.Width,ui.hover.Card.Height)){
                ui.hover.Card.DrawToBitmap(bitmap,ui.hover.Card.ClientRectangle);

            }
            ui.ExitThreadCore();
        }
        return 0;
    }
    [STAThread]static int Main(string[] args){
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if(Array.IndexOf(args,"--self-test")>=0)return SelfTest();
        if(Array.IndexOf(args,"--probe")>=0){
            var h=HealthCheck().GetAwaiter().GetResult();
            if(h==null||!h.edge)return 3;
            var r=CatalogCheck().GetAwaiter().GetResult();
            return r.Ready?0:r.state==State.LoginNeeded?4:5;
        }
        bool first;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\HFUT_AI4S_Relay_Only_v1",out first)){
            if(!first){signal.Set();return 0;}
            try{
                bool initial=!File.Exists(Path.Combine(Extension,"pair.js"));
                try{Prepare();}catch{MessageBox.Show("请将整个压缩包解压至可写文件夹，并保留 edge 和 runtime 两个目录。",Title);return 37;}
                using(var app=new RelayStatus(signal,false)){app.firstRun=initial;Application.Run(app);}
            }catch{MessageBox.Show("启动未完成，请检查运行文件和目录权限。",Title);return 1;}
        }
        return 0;
    }
}
