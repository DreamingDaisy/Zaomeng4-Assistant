using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private UpdatePreferences updates=new();
    private string updateStatus="";
    private Action? renderUpdateStatus;
    private CancellationTokenSource? updateOperation;
    private ReleaseUpdate? availableUpdate;
    private ReleaseUpdate? pendingUpdate;
    private string? pendingZip;
    private bool closingForUpdate;
    private bool promptOnReturn;
    private Action? deferredUpdateFailure;
    private string? lastOpenedUpdateUrl;
    private string SkippedUpdatePath=>Path.Combine(store.DirectoryPath,"skipped-update-version.txt");
    private string UpdateZipPath=>Path.Combine(store.DirectoryPath,"UpdateCache",ReleaseUpdate.AssetName);

    private string? ReadSkippedUpdateVersion()
    {
        try
        {
            var file=new FileInfo(SkippedUpdatePath);
            if(file.Exists && file.Length<40 && File.ReadAllText(file.FullName).Trim() is {Length:>0} version)
                return version;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private void SaveSkippedUpdateVersion(string version)
    {
        try
        {
            Directory.CreateDirectory(store.DirectoryPath);
            File.WriteAllText(SkippedUpdatePath,version);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { SetUpdateStatus("无法保存提醒设置，请检查档案目录的写入权限。"); }
    }

    private void ClearSkippedUpdateVersion()
    {
        try { File.Delete(SkippedUpdatePath); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { SetUpdateStatus("无法清除提醒设置，请检查档案目录的写入权限。"); }
    }

    private bool IsUpdateMuted(Version version)=>ReadSkippedUpdateVersion()==version.ToString();

    private void InitializeUpdates()
    {
        try{updates=UpdatePreferences.Load(store.DirectoryPath,AppContext.BaseDirectory);}
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {updateStatus="更新设置无法读取，请重新保存。";}
        Closed+=(_,_)=>updateOperation?.Cancel();
        Activated+=(_,_)=>Dispatcher.BeginInvoke(new Action(OfferDownloadedUpdate));
        Closing+=(_,e)=>{
            if(!closingForUpdate || e.Cancel || pendingZip==null || pendingUpdate==null)return;
            if(!CanInstallUpdate()){e.Cancel=true;SetUpdateStatus("请先结束正在执行的操作。");return;}
            if(updateHandoffLaunched)return;
            try{UpdateInstaller.Launch(pendingZip,pendingUpdate,store.DirectoryPath);}
            catch(Exception ex)
            {
                e.Cancel=true;
                SetUpdateStatus("安装未开始，请检查目录写入权限和更新包。");
                ShowUpdateFailureDialog("更新未开始",updateStatus+"\n"+ex.Message,pendingUpdate.Repository,pendingUpdate);
            }
        };
    }

    private void SetUpdateStatus(string value,bool showInFooter=false)
    {
        updateStatus=value;
        if(showInFooter)FooterStatus.Text=value;
        renderUpdateStatus?.Invoke();
    }

    private FrameworkElement BuildUpdateSettings()
    {
        var body=new StackPanel();
        var top=new DockPanel();
        var check=Button("检查更新",()=>_ = CheckReleaseAsync(true),true);
        check.Margin=new(8,0,0,0);
        DockPanel.SetDock(check,Dock.Right);top.Children.Add(check);
        var news=Button("版本公告",()=>ShowReleaseNotice(false));
        DockPanel.SetDock(news,Dock.Right);top.Children.Add(news);
        top.Children.Add(VersionHeader("软件更新", ReleaseUpdate.Current.ToString()));
        body.Children.Add(top);
        var status=Text("",13,false,"MutedBrush");
        status.Margin=new(0,10,0,6);
        AutomationProperties.SetName(status,"更新状态");
        body.Children.Add(status);
        var actions=new WrapPanel();
        var releasePage=Button("前往发布页",()=>OpenExternalReleaseUrl(ReleaseUpdate.ReleasePageUri(updates.Repository)));
        var view=Button("",ReviewUpdate,true);
        var install=Button("重启并安装",ReviewUpdate,true);
        actions.Children.Add(releasePage);
        actions.Children.Add(view);
        actions.Children.Add(install);
        body.Children.Add(actions);
        var source=new DockPanel{Margin=new(0,8,0,10)};
        string DisplaySource()=>updates.Repository==UpdatePreferences.BuiltIn?"":updates.Repository;
        var repo=new TextBox {Text=DisplaySource(),Tag="自定义 GitHub 仓库，留空使用内置来源",MaxLength=160};
        AutomationProperties.SetName(repo,"GitHub 更新仓库");
        var save=Button("保存来源",()=>{});
        save.Margin=new(8,0,0,0);
        DockPanel.SetDock(save,Dock.Right);
        source.Children.Add(save);source.Children.Add(repo);
        body.Children.Add(source);
        var autoCheck=new CheckBox {Content="启动时检查并下载正式版，发现更新先询问",IsChecked=updates.Automatic};
        body.Children.Add(autoCheck);
        var hint=HelpText("仅填写你信任的公开 GitHub 仓库。清空并保存可恢复默认来源。取消勾选可关闭启动检查。");
        hint.Margin=new(0,6,0,0);
        body.Children.Add(hint);
        void Refresh()
        {
            bool busy=updateOperation!=null;
            bool edited=repo.Text.Trim()!=DisplaySource();
            repo.IsEnabled=save.IsEnabled=autoCheck.IsEnabled=!busy;
            check.IsEnabled=!busy && !edited && updates.Repository!="" && captureDirectory==null;
            releasePage.Visibility=updates.Repository!=""?Visibility.Visible:Visibility.Collapsed;
            releasePage.IsEnabled=!edited;
            view.Content=$"查看 v{availableUpdate?.Version} 更新";
            view.Visibility=availableUpdate!=null && pendingUpdate==null && !edited && !busy ? Visibility.Visible:Visibility.Collapsed;
            install.Visibility=pendingUpdate!=null && !edited && !busy ? Visibility.Visible:Visibility.Collapsed;
            status.Text=edited?"来源有改动，保存后生效。":updateStatus!=""?updateStatus:
                updates.Repository==""?"尚未设置更新来源，不会联网检查。":updates.Repository==UpdatePreferences.BuiltIn?"已绑定内置更新源。":"更新来源  github.com/"+updates.Repository;
        }
        renderUpdateStatus=Refresh;
        void SavePreferences(bool changeSource)
        {
            try
            {
                string value=changeSource?UpdatePreferences.Normalize(repo.Text):updates.Repository;
                if(changeSource && value=="")value=UpdatePreferences.BuiltIn;
                var next=new UpdatePreferences(value,autoCheck.IsChecked==true);
                next.Save(store.DirectoryPath);
                if(value!=updates.Repository)
                {
                    availableUpdate=pendingUpdate=null;
                    pendingZip=null;
                    promptOnReturn=false;
                    deferredUpdateFailure=null;
                    ClearSkippedUpdateVersion();
                }
                updates=next;
                if(changeSource)repo.Text=DisplaySource();
                SetUpdateStatus(value==""?"未设置更新来源，不会联网检查。":
                    next.Automatic?"已保存。启动时将检查更新，也可立即检查。":"已关闭启动检查，仍可手动检查。");
            }
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                autoCheck.IsChecked=updates.Automatic;
                AppDialog.ShowMessage(this,"设置未保存",ex.Message);
            }
        }
        save.Click+=(_,_)=>SavePreferences(true);
        autoCheck.Click+=(_,_)=>SavePreferences(false);
        repo.TextChanged+=(_,_)=>Refresh();
        Refresh();
        var card=Card(body);card.Margin=new(0,0,0,16);
        return card;
    }

    private static HttpClient UpdateHttpClient()=>new(new HttpClientHandler {AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromSeconds(25)};

    private static string UpdateError(Exception error)=>error switch
    {
        OperationCanceledException=>"连接更新服务器超时，请检查网络后重试。",
        InvalidDataException=>error.Message,
        HttpRequestException or HttpIOException=>"下载中断或连接失败，请检查网络后重试。",
        IOException or UnauthorizedAccessException=>"无法读写更新缓存，请检查目录权限和磁盘空间。",
        _=>"更新信息无法验证，已保留当前版本。"
    };

    private async Task CheckReleaseAsync(bool manual)
    {
        if(readOnlyUseBuild || captureDirectory!=null || updates.Repository=="" || updateOperation!=null ||
            !manual && !updates.Automatic)return;
        using var operation=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        updateOperation=operation;
        try
        {
            promptOnReturn=false;
            deferredUpdateFailure=null;
            SetUpdateStatus("正在检查 GitHub 正式版…");
            using var http=UpdateHttpClient();
            var client=new ReleaseClient(http);
            var update=await client.Check(updates.Repository,operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            availableUpdate=update;
            pendingUpdate=null;
            pendingZip=null;
            if(update==null){SetUpdateStatus($"当前已是最新正式版 · {DateTime.Now:MM-dd HH:mm} 检查");return;}
            if(!manual && IsUpdateMuted(update.Version))
            {
                SetUpdateStatus($"已忽略 v{update.Version} 的更新提醒，可在设置中手动更新。");
                return;
            }
            var zip=UpdateZipPath;
            if(File.Exists(zip) && new FileInfo(zip).Length==update.Size)
            {
                await using var file=File.OpenRead(zip);
                if(Convert.ToHexString(await SHA256.HashDataAsync(file,operation.Token))==update.Sha256)
                {
                    pendingZip=zip;
                    pendingUpdate=update;
                }
            }
            promptOnReturn=true;
            SetUpdateStatus(AvailableUpdateStatus(update));
        }
        catch(Exception e)
        {
            SetUpdateStatus(UpdateError(e));
            if(manual && IsVisible)ShowUpdateFailureDialog("检查更新失败",updateStatus,updates.Repository);
        }
        finally
        {
            updateOperation=null;
            renderUpdateStatus?.Invoke();
        }
        if(IsVisible && (manual || IsActive))OfferAvailableUpdate(manual);
    }

    private bool IsDownloaded(ReleaseUpdate release)=>pendingZip!=null && ReferenceEquals(pendingUpdate,release);

    private string AvailableUpdateStatus(ReleaseUpdate release)=>IsDownloaded(release)
        ? $"v{release.Version} 已下载并通过 SHA-256 校验，等待重启安装。"
        : $"发现新版本 v{release.Version}（{release.Size/1048576d:N1} MB），等待确认更新。";

    private async Task DownloadAndInstallUpdateAsync(ReleaseUpdate release)
    {
        if(updateOperation!=null || captureDirectory!=null || readOnlyUseBuild)return;
        using var operation=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        updateOperation=operation;
        string? partial=null;
        try
        {
            SetUpdateStatus($"正在下载 v{release.Version}（{release.Size/1048576d:N1} MB）并校验 SHA-256…",showInFooter:true);
            var zip=UpdateZipPath;
            var cache=Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
            partial=Path.Combine(cache.FullName,Guid.NewGuid().ToString("N")+".part");
            using var http=UpdateHttpClient();
            var client=new ReleaseClient(http,ReleaseMirrors.BuiltIn);
            await client.Download(release,partial,operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            File.Move(partial,zip,true);
            partial=null;
            pendingZip=zip;
            pendingUpdate=release;
        }
        catch(Exception e)
        {
            SetUpdateStatus(UpdateError(e),showInFooter:true);
            if(IsVisible)ShowUpdateFailureDialog("下载更新失败",updateStatus,release.Repository,release);
            return;
        }
        finally
        {
            if(partial!=null)try{File.Delete(partial);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            updateOperation=null;
            renderUpdateStatus?.Invoke();
        }
        StartUpdateInstall(release);
    }

    private bool CanInstallUpdate()=>!HasActiveWriteOperation && !readingResources &&
        !AccountState.Busy && !accountUiClosed && !closingForUpdateDialog;
    private bool closingForUpdateDialog, updateHandoffLaunched;

    private void StartUpdateInstall(ReleaseUpdate release) => _ = StartUpdateInstallAsync(release);

    private async Task StartUpdateInstallAsync(ReleaseUpdate release)
    {
        if(!IsDownloaded(release) || closingForUpdate || updateHandoffLaunched || captureDirectory!=null || readOnlyUseBuild)return;
        if(!CanInstallUpdate() || UpdatePromptBlocked)
        {
            promptOnReturn=true;
            SetUpdateStatus($"v{release.Version} 已下载并校验完成，请在当前操作结束后点击「重启并安装」。",showInFooter:true);
            return;
        }
        var zip = pendingZip;
        if (zip is null) return;
        closingForUpdateDialog = true;
        bool clearDirtyOnClose = false;
        try
        {
            if (dirty)
            {
                var response = AppDialog.ShowMessage(this, "保存更改后安装更新？", "你有未保存的更改。", "保存并更新", "不保存更新", "继续编辑");
                if (response == DialogChoice.Cancel || response == DialogChoice.Primary && !TrySave())
                {
                    promptOnReturn = true;
                    SetUpdateStatus($"已取消重启，v{release.Version} 仍可在设置中随时安装。", showInFooter: true);
                    return;
                }
                clearDirtyOnClose = true;
            }
            if (accountUiClosed || HasActiveWriteOperation || readingResources || AccountState.Busy)
            {
                promptOnReturn = true;
                SetUpdateStatus("当前有操作正在进行，请稍后重试安装。");
                return;
            }
            IsEnabled = false;
            SetUpdateStatus($"正在准备安装 v{release.Version}，请稍候…", showInFooter: true);
            await Task.Run(() => UpdateInstaller.Launch(zip, release, store.DirectoryPath));
            if (clearDirtyOnClose) dirty = false;
            updateHandoffLaunched = true;
        }
        catch(Exception ex)
        {
            IsEnabled = true;
            SetUpdateStatus("安装未开始，请检查目录写入权限和更新包。", showInFooter: true);
            if (!accountUiClosed) ShowUpdateFailureDialog("更新未开始", updateStatus + "\n" + ex.Message, release.Repository, release);
            return;
        }
        finally
        {
            closingForUpdateDialog = false;
        }
        if (accountUiClosed) return;
        closingForUpdate = true;
        try { Close(); }
        finally
        {
            closingForUpdate = false;
            if (!accountUiClosed)
            {
                IsEnabled = true;
                _ = ResetStaleUpdateHandoffAsync();
            }
        }
    }

    private async Task ResetStaleUpdateHandoffAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(62));
        if (!accountUiClosed && !closingForUpdate) updateHandoffLaunched = false;
    }

    // The notice closes before the first-run tour is dispatched.
    private bool UpdatePromptBlocked=>releaseNotice!=null || ShouldAutoStartOnboarding() ||
        OnboardingLayer.Visibility==Visibility.Visible;

    private void ReviewUpdate()
    {
        if(availableUpdate==null || updateOperation!=null)return;
        promptOnReturn=true;
        if(releaseNotice!=null)releaseNotice.Activate();
        else OfferAvailableUpdate(true);
    }

    private void OfferDownloadedUpdate()=>OfferAvailableUpdate(false);

    private void OfferAvailableUpdate(bool manual)
    {
        if(!promptOnReturn || !IsVisible || (!manual && !IsActive) || !IsEnabled || UpdatePromptBlocked ||
            updateOperation!=null || closingForUpdate)return;
        if(deferredUpdateFailure is {} failure)
        {
            deferredUpdateFailure=null;
            promptOnReturn=false;
            failure();
            return;
        }
        if(availableUpdate is not {} release)return;
        if(!CanInstallUpdate())
        {
            if(manual)SetUpdateStatus("请在当前操作结束后再更新。");
            return;
        }
        promptOnReturn=false;
        ShowUpdateAvailableDialog(release,IsDownloaded(release));
    }

    private void ShowUpdateAvailableDialog(ReleaseUpdate release,bool downloaded)
    {
        var dialog=new AppDialog(this,"发现新版本",Math.Min(600,SystemParameters.WorkArea.Width));
        var header=new WrapPanel();
        header.Children.Add(Text($"v{ReleaseUpdate.Current}  →  v{release.Version}",18,true));
        var badge=Pill(Text("发现新版本",12,true,"AccentBrush"));
        badge.BorderThickness=new(1);
        badge.SetResourceReference(Border.BorderBrushProperty,"TintBorderBrush");
        badge.Margin=new(12,0,8,0);
        header.Children.Add(badge);
        header.Children.Add(NeutralPill(MonoText($"{release.Size/1048576d:N1} MB")));
        dialog.Body.Children.Add(header);
        var source=release.Repository==UpdatePreferences.BuiltIn?"官方 GitHub 仓库":"github.com/"+release.Repository;
        var subtitle=HelpText($"来源：{source} · 更新过程会自动保留本地档案、配置与运行记录。");
        subtitle.Margin=new(0,8,0,0);
        dialog.Body.Children.Add(subtitle);
        if(!string.IsNullOrWhiteSpace(release.Notes))
        {
            var notes=BuildRichAnnouncementText(release.Notes);
            notes.FontSize=13;
            notes.LineHeight=24;
            var card=Callout(new ScrollViewer {Content=notes,MaxHeight=220,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            card.Margin=new(0,14,0,0);
            dialog.Body.Children.Add(card);
        }
        bool wasMuted=IsUpdateMuted(release.Version);
        var mute=new CheckBox {Content="下次更新前不再提醒此版本",IsChecked=wasMuted,Margin=new(0,12,0,0)};
        dialog.Body.Children.Add(mute);
        var hint=HelpText("勾选后将在下次发布更新版本前不再自动弹出，之后仍可在「设置 → 软件更新」手动检查。");
        hint.Margin=new(0,4,0,0);
        dialog.Body.Children.Add(hint);
        var page=ReleaseUpdate.ReleasePageUri(release.Repository,release.Version);
        dialog.Actions.Children.Add(Button("前往发布页",()=>OpenExternalReleaseUrl(page)));
        dialog.AddAction("暂不更新",DialogChoice.Cancel);
        dialog.AddAction(downloaded?"立即重启并安装":"立即更新",DialogChoice.Primary,true,isDefault:true);
        closingForUpdateDialog=true;
        try{dialog.ShowDialog();}finally{closingForUpdateDialog=false;}
        if(dialog.Choice!=DialogChoice.Primary)
        {
            if(mute.IsChecked==true)
            {
                SaveSkippedUpdateVersion(release.Version.ToString());
                if(IsUpdateMuted(release.Version))
                    SetUpdateStatus($"已忽略 v{release.Version} 的自动提醒，下次发布更新版本时再提示。");
            }
            else if(wasMuted)
            {
                ClearSkippedUpdateVersion();
                if(!IsUpdateMuted(release.Version))SetUpdateStatus(AvailableUpdateStatus(release));
            }
            return;
        }
        ClearSkippedUpdateVersion();
        if(IsDownloaded(release))StartUpdateInstall(release);
        else _=DownloadAndInstallUpdateAsync(release);
    }

    private void OpenExternalReleaseUrl(Uri uri)
    {
        if(!uri.IsAbsoluteUri || uri.Scheme!="https" || !uri.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort || uri.UserInfo!="")return;
        if(captureDirectory!=null){lastOpenedUpdateUrl=uri.AbsoluteUri;return;}
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true})?.Dispose(); }
        catch(Exception)
        {
            SetUpdateStatus($"无法打开浏览器，请手动访问 {uri.AbsoluteUri}",showInFooter:true);
        }
    }

    private void ShowUpdateFailureDialog(string title,string reason,string repository,ReleaseUpdate? release=null)
    {
        if(UpdatePromptBlocked)
        {
            deferredUpdateFailure=()=>ShowUpdateFailureDialog(title,reason,repository,release);
            promptOnReturn=true;
            return;
        }
        var page=ReleaseUpdate.ReleasePageUri(repository,release?.Version);
        var direct=release==null?null:ReleaseUpdate.DirectDownloadUri(release);
        var dialog=new AppDialog(this,title,Math.Min(580,SystemParameters.WorkArea.Width));
        dialog.Body.Children.Add(Pill(Text("自动更新未完成",12,true,"ErrorBrush"),"ErrorTintBrush"));
        var detail=Text(reason,13,false,"TextBrush");
        detail.LineHeight=21;
        detail.Margin=new(0,8,0,14);
        dialog.Body.Children.Add(detail);

        var links=new StackPanel();
        links.Children.Add(Text("手动下载更新",14,true));
        void AddLink(string label,Uri url)
        {
            var caption=HelpText(label);
            caption.Margin=new(0,8,0,4);
            links.Children.Add(caption);
            var field=MonoInput(url.AbsoluteUri);
            field.IsReadOnly=true;
            field.TextWrapping=TextWrapping.Wrap;
            AutomationProperties.SetName(field,label);
            links.Children.Add(field);
        }
        AddLink("GitHub 发布页",page);
        if(direct!=null)AddLink("安装包直链（Zaomeng-Windows.zip）",direct);
        var guide=HelpText("自动更新遇到网络或权限问题时，可手动下载最新版 Zaomeng-Windows.zip 并完整解压覆盖原程序目录；原有的 UserData 本地档案与配置会自动保留。");
        guide.Margin=new(0,10,0,0);
        links.Children.Add(guide);
        var feedback=Text("已复制链接到剪贴板",12,false,"SuccessBrush");
        feedback.Visibility=Visibility.Collapsed;
        feedback.Margin=new(0,8,0,0);
        links.Children.Add(feedback);
        dialog.Body.Children.Add(Callout(links));
        dialog.Actions.Children.Add(Button("复制链接",()=>{
            try
            {
                Clipboard.SetText((direct??page).AbsoluteUri);
                feedback.Text="已复制链接到剪贴板";
                feedback.SetResourceReference(TextBlock.ForegroundProperty,"SuccessBrush");
            }
            catch(System.Runtime.InteropServices.ExternalException)
            {
                feedback.Text="剪贴板暂时不可用，请选中上方链接手动复制。";
                feedback.SetResourceReference(TextBlock.ForegroundProperty,"ErrorBrush");
            }
            feedback.Visibility=Visibility.Visible;
        }));
        dialog.AddAction("关闭",DialogChoice.Cancel);
        dialog.AddAction("前往手动下载",DialogChoice.Primary,true,isDefault:true);
        dialog.ShowDialog();
        if(dialog.Choice==DialogChoice.Primary)OpenExternalReleaseUrl(page);
    }
}
