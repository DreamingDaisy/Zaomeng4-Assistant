using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using DreamAssistant.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DreamAssistant.Desktop;

// The forum is an independent web session. Only the game group's own sign
// control or its sign-in response is evidence. Page text is never exported.
internal sealed class ForumSignInWindow : Window
{
    private const string GroupUrl="https://my.4399.com/forums/mtag-82186";
    private readonly WebView2 browser=new();
    private readonly TaskCompletionSource<string> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly TextBlock status=new() {Text="请在官方论坛登录。页面显示已签到时会自动核对。",TextWrapping=TextWrapping.Wrap};
    private readonly Button send=new() {Content="在群组页面签到",IsEnabled=false};
    private bool attempted,closed,closingCheck;
    private int navigation;

    private static bool Official(Uri url)=>url.Scheme=="https" && url.IsDefaultPort &&
        url.Host=="my.4399.com" && string.IsNullOrEmpty(url.UserInfo);
    internal static bool IsGroup(string? address)=>Uri.TryCreate(address,UriKind.Absolute,out var url) && Official(url) &&
        url.AbsolutePath.TrimEnd('/') is "/forums/mtag-82186" or "/forums/mtag-tagid-82186";

    // A post about having signed in, the controls of a different group, and an
    // unlabelled success code are not sign-in receipts.
    internal static string ReadReceipt(string text)
    {
        if(text.Length is 0 or >65536)return "unknown";
        string? message=null;
        try
        {
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions {MaxDepth=12});
            static string? Message(JsonElement obj)
            {
                if(obj.ValueKind==JsonValueKind.String)return obj.GetString();
                if(obj.ValueKind!=JsonValueKind.Object)return null;
                foreach(string key in new[]{"msg","message","info"})
                    if(obj.TryGetProperty(key,out var field) && field.ValueKind==JsonValueKind.String)
                        return field.GetString();
                return null;
            }
            var data=doc.RootElement;
            message=Message(data);
            if(data.ValueKind==JsonValueKind.Object && data.TryGetProperty("data",out var inner))message??=Message(inner);
        }
        catch(JsonException){if(text.Length<160 && !text.Contains('<'))message=text;}
        if(string.IsNullOrWhiteSpace(message)||message.Length>256)return "unknown";
        message=Regex.Replace(message,@"\s+","");
        if(Regex.IsMatch(message,@"未签到|失败|错误|没有签到|未登录|请登录|不成功|不能签到"))return "unknown";
        if(Regex.IsMatch(message,@"^(?:亲[，,]?)?(?:您|你)?(?:今天|今日)?(?:已经|已)(?:成功)?签(?:过)?到|^(?:您|你)?(?:今天|今日)签过到|^(?:请勿|不能)?重复签到"))return "already";
        return Regex.IsMatch(message,@"^(?:恭喜[你您]?[，,]?)?(?:您|你)?(?:今日|今天)?(?:签到成功|成功签到)(?:[！!。，,~～]|$)")?"confirmed":"unknown";
    }

    // Only a small, visible group-level control can prove today's state.
    // No request is sent by inspection. The optional click is a user action.
    private const string Scan="""
        () => {
          const clean = s => (s||'').replace(/\s+/g,'').replace(/[！!。]+$/,'');
          const candidates = document.querySelectorAll('button,a,input[type=button],[role=button],[class*=sign i],[id*=sign i],[class*=qiandao i],[id*=qiandao i],.btn_qd,.qd_btn');
          let ready=null;
          for(const node of candidates){
            if(node.closest('article,blockquote,textarea,[contenteditable=true],.post,.reply,.comment,.thread,.post-content,.thread_list,[data-comment-id]'))continue;
            if(!node.getClientRects().length || getComputedStyle(node).visibility!=='visible' || getComputedStyle(node).opacity==='0')continue;
            const group=node.closest('[data-tagid],[data-tag-id],[tagid]');
            if(group && (group.getAttribute('data-tagid')||group.getAttribute('data-tag-id')||group.getAttribute('tagid'))!=='82186')continue;
            const labeled=node.closest('[class*=sign i],[id*=sign i],[class*=qiandao i],[id*=qiandao i],[onclick*=sign i],.btn_qd,.qd_btn,[data-tagid="82186"]');
            if(!labeled && !node.matches('button,input[type=button],[role=button]'))continue;
            const text=clean(node.matches('input')?node.value:node.innerText);
            const labels=[text,clean(node.title),clean(node.getAttribute('aria-label'))];
            if(labels.some(s=>/^(今日|今天)?(已|已经)(成功)?签(过)?到(了)?(连续签到\d+天)?$/.test(s)))return {state:'already'};
            if(!node.disabled && node.getAttribute('aria-disabled')!=='true' &&
                labels.some(s=>/^(立即|我要|点击|今日|每天|群组)?签到$/.test(s)))ready=node;
          }
          return ready?{state:'ready',node:ready}:{state:'unknown'};
        }
        """;
    // Offline, on the isolated about:blank document used by the desktop checks.
    internal static async Task<bool> VerifyOfflineAsync(CoreWebView2 browser)
    {
        if(browser.Source!="about:blank" || !IsGroup(GroupUrl) || IsGroup(GroupUrl+"0") ||
            IsGroup("https://my.4399.com.evil.example/forums/mtag-82186") ||
            IsGroup("https://my.4399.com/forums/thread-82186") ||
            ReadReceipt("""{"data":{"msg":"您今天已签到！"}}""")!="already" ||
            ReadReceipt("""{"message":"签到成功！获得积分"}""")!="confirmed" ||
            ReadReceipt("""{"code":200}""")!="unknown" || ReadReceipt("签到失败，请登录")!="unknown")
            return false;
        string fixture="""
            (() => {
                const inspect=SCAN;
                const test=document.createElement('div');document.body.appendChild(test);
                try{
                    test.innerHTML='<article><a class="signin">已签到</a></article><div class="comment"><button>已签到</button></div><div data-tagid="12"><button>已签到</button></div><button hidden>已签到</button><div>我今天已签到了</div>';
                    if(inspect().state!=='unknown')return false;
                    const target=document.createElement('button');
                    target.textContent='签到';target.className='sign-btn';test.appendChild(target);
                    if(inspect().state!=='ready')return false;
                    target.addEventListener('click',()=>{target.textContent='今日已签到';});
                    inspect().node.click();
                    if(inspect().state!=='already')return false;
                    target.textContent='签到失败';return inspect().state==='unknown';
                }finally{test.remove();}
            })()
            """.Replace("SCAN",Scan);
        return await browser.ExecuteScriptAsync(fixture)=="true";
    }

    private string Monitor()=>"""
        (() => {
          const marker=NONCE;
          const inspect=SCAN;
          const notify=state=>window.chrome.webview.postMessage(JSON.stringify({nonce:marker,state}));
          let previous='',waiting=false,clicked=false;
          const check=()=>{
            waiting=false;
            const {state}=inspect();
            if(state!==previous){const done=clicked && state==='already';previous=state;notify(done?'confirmed':state);}
          };
          document.addEventListener('click',event=>{
            const {node}=inspect();
            if(node && node.contains(event.target)){clicked=true;notify('clicked');}
          },true);
          new MutationObserver(()=>{if(!waiting){waiting=true;setTimeout(check,90);}})
            .observe(document.documentElement,{childList:true,subtree:true,characterData:true,attributes:true,
                attributeFilter:['class','style','title','aria-label','value','disabled']});
          check();
        })()
        """.Replace("NONCE",JsonSerializer.Serialize(nonce)).Replace("SCAN",Scan);

    private void Observe(string? state)
    {
        if(closed || result.Task.IsCompleted)return;
        if(state is "already" or "confirmed")
        {
            result.TrySetResult(state);
            return;
        }
        if(state=="clicked")attempted=true;
        send.IsEnabled=state=="ready" && !attempted && !closingCheck;
        status.Text=attempted ? "已点签到，等候群组确认。若网页已显示签到，请点「重新核对」，无需重复提交。" :
            state=="ready" ? "请核对当前论坛账号。点网页的签到或上方按钮，任一方式即可。" :
            "请登录洪荒大劫篇群组并完成签到。若已在别处签到，请点「重新核对」。";
    }

    private static bool WebFailure(Exception e)=>e is IOException or InvalidOperationException or
        System.Runtime.InteropServices.COMException or ArgumentException or TimeoutException or TaskCanceledException;

    private async Task<string> Inspect(bool click=false)
    {
        var core=browser.CoreWebView2;
        if(core==null || !IsGroup(core.Source))return "unknown";
        int version=navigation;
        var body=click?"if (r.state==='ready') {r.node.click();return 'clicked';}":"";
        var js="(()=>{const r=("+Scan+")();"+body+"return r.state;})()";
        try
        {
            var label=await core.ExecuteScriptAsync(js).WaitAsync(TimeSpan.FromSeconds(2));
            if(closed || version!=navigation || !IsGroup(core.Source))return "unknown";
            return label switch { "\"already\""=>"already","\"ready\""=>"ready","\"clicked\""=>"clicked",_=>"unknown" };
        }
        catch(Exception e) when(WebFailure(e)){return "unknown";}
    }

    private ForumSignInWindow(Window owner,string profile,CancellationToken token)
    {
        if(owner.IsVisible)Owner=owner;
        Title="群组签到 · 造梦行囊";Width=1050;Height=760;MinWidth=800;MinHeight=550;
        WindowSizing.Attach(this);
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResizeWithGrip;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        FontFamily=owner.FontFamily;SetResourceReference(BackgroundProperty,"CardBrush");SetResourceReference(ForegroundProperty,"TextBrush");
        Icon=owner.Icon;
        var layout=BrowserWindowShell.Create(this,new TextBlock {Text="洪荒大劫篇 · 官方群组签到",FontSize=16,FontWeight=FontWeights.SemiBold});
        var toolbar=new WrapPanel{Margin=new(20,10,20,10)};
        var refresh=new Button {Content="重新核对",IsEnabled=false};
        send.SetResourceReference(StyleProperty,"PrimaryButton");
        toolbar.Children.Add(send);
        toolbar.Children.Add(refresh);
        DockPanel.SetDock(toolbar,Dock.Top);
        layout.Children.Add(toolbar);
        BrowserWindowShell.AddFooter(layout,status);
        layout.Children.Add(browser);
        var cancellation=token.Register(()=>Dispatcher.BeginInvoke(new Action(()=>{if(!closed)Close();})));
        Closing+=async(_,args)=>{
            if(result.Task.IsCompleted||closed||token.IsCancellationRequested)return;
            args.Cancel=true;
            if(closingCheck)return;
            closingCheck=true;
            send.IsEnabled=refresh.IsEnabled=false;
            await Task.Yield();
            if(!closed && IsGroup(browser.CoreWebView2?.Source))
            {
                if(attempted)await Task.WhenAny(result.Task,Task.Delay(900));
                if(!closed && !result.Task.IsCompleted && await Inspect()=="already")Observe("already");
            }
            result.TrySetResult(attempted?"unverified":"closed");
        };
        Closed+=(_,_)=>{
            closed=true;
            cancellation.Dispose();
            browser.Dispose();
            result.TrySetResult(attempted?"unverified":"closed");
        };
        Loaded+=async(_,_)=>{
            try
            {
                var env=await CoreWebView2Environment.CreateAsync(userDataFolder:Path.GetFullPath(profile));
                if(closed)return;await browser.EnsureCoreWebView2Async(env);if(closed)return;
                var core=browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled=false;core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsPasswordAutosaveEnabled=false;core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.AreDefaultScriptDialogsEnabled=false;
                core.NavigationStarting+=(_,e)=>{
                    if(!OfficialLoginWindow.AllowedNavigation(e.Uri))
                    {
                        e.Cancel=true;
                        if(e.Uri=="http://my.4399.com/forums/mtag-82186")core.Navigate(GroupUrl);
                        return;
                    }
                    navigation++;send.IsEnabled=false;
                };
                core.NewWindowRequested+=(_,e)=>{e.Handled=true;if(e.IsUserInitiated && OfficialLoginWindow.AllowedNavigation(e.Uri))core.Navigate(e.Uri);};
                core.PermissionRequested+=(_,e)=>e.State=CoreWebView2PermissionState.Deny;
                core.DownloadStarting+=(_,e)=>e.Cancel=true;
                core.NavigationCompleted+=async(_,e)=>{
                    if(closed)return;
                    refresh.IsEnabled=true;
                    if(!e.IsSuccess || !IsGroup(core.Source))
                    {
                        status.Text="请在官方网页完成登录，再点「重新核对」返回洪荒大劫篇群组。";
                        return;
                    }
                    try{await core.ExecuteScriptAsync(Monitor());}
                    catch(Exception ex) when(WebFailure(ex)){if(!closed)status.Text="页面核对失败，请重新核对。";}
                };
                core.WebMessageReceived+=(_,e)=>{
                    if(closed || !IsGroup(e.Source) || !IsGroup(core.Source))return;
                    try
                    {
                        using var message=JsonDocument.Parse(e.TryGetWebMessageAsString());
                        var root=message.RootElement;
                        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("nonce",out var marker) ||
                            marker.ValueKind!=JsonValueKind.String || marker.GetString()!=nonce)return;
                        if(root.TryGetProperty("state",out var v) && v.ValueKind==JsonValueKind.String)Observe(v.GetString());
                    }
                    catch(Exception ex) when(ex is JsonException or InvalidOperationException){}
                };
                core.WebResourceResponseReceived+=async(_,e)=>{
                    if(closed || !attempted || !IsGroup(core.Source) || e.Request.Method!="POST" ||
                        !Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var uri) || !Official(uri) ||
                        !uri.AbsolutePath.Equals("/forums/grade-signIn",StringComparison.OrdinalIgnoreCase) ||
                        e.Response.StatusCode!=200)return;
                    int version=navigation;
                    try
                    {
                        using var stream=await e.Response.GetContentAsync();
                        if(stream==null)return;
                        using var reader=new StreamReader(stream,Encoding.UTF8);
                        char[] buffer=new char[65537];
                        var count=await reader.ReadBlockAsync(buffer.AsMemory());
                        if(closed || version!=navigation || !IsGroup(core.Source) || count>=buffer.Length)return;
                        var receipt=ReadReceipt(new string(buffer,0,count));
                        if(receipt!="unknown")Observe(receipt);
                    }
                    catch(Exception ex) when(WebFailure(ex)){}
                };
                core.Navigate(GroupUrl);
            }
            catch(Exception ex) when(WebFailure(ex)){result.TrySetResult("unavailable");}
        };
        send.Click+=async(_,_)=>{
            if(attempted||closed||closingCheck)return;
            send.IsEnabled=false;
            Observe(await Inspect(true));
        };
        refresh.Click+=async(_,_)=>{
            if(closed || closingCheck || browser.CoreWebView2 is not {} core)return;
            if(await Inspect()=="already"){Observe("already");return;}
            if(!closed && !result.Task.IsCompleted)
            {
                status.Text="正在只读核对群组状态…";
                try{core.Navigate(GroupUrl);}
                catch(Exception e) when(WebFailure(e)){status.Text="网页暂时无法刷新，请稍后核对。";}
            }
        };
    }

    internal static async Task<DailyStepReply> RunAsync(Window owner,string profile,DailyWorkflow flow,int step,Guid runId,CancellationToken token)
    {
        var window=new ForumSignInWindow(owner,profile,token);window.Show();var response=await window.result.Task;
        if(!window.closed)window.Close();
        return response switch
        {
            "confirmed"=>new(runId,flow.Key,step,"confirmed",200,[],Detail:"洪荒大劫篇群组签到成功。"),
            "already"=>new(runId,flow.Key,step,"rejected",0,null,"AlreadyCompleted",Detail:"官方群组显示今日已签到，无需再次提交。"),
            "unverified"=>new(runId,flow.Key,step,"uncertain",null,null,"StateUnverified",Detail:"已点签到，未读到明确结果，请在官方群组核对。"),
            _=>new(runId,flow.Key,step,"rejected",0,null,"StateUnverified",Detail:response=="unavailable"?
                "论坛页面初始化失败，请检查 WebView2。" : "关闭页面前未读到签到状态，已跳过。可在官方群组确认后重新核对。")
        };
    }
}
