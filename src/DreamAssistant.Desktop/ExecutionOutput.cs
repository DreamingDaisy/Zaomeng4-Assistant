using System.Windows;
using System.Windows.Automation;
using System.Windows.Documents;
using DreamAssistant.Core;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace DreamAssistant.Desktop;

public partial class MainWindow
{
    private sealed record OutputEntry(DateTime Time, string Message, OutputTone Tone);
    private static string OutputBrush(OutputTone tone) => tone switch
    {
        OutputTone.Success => "SuccessBrush", OutputTone.Review => "WarningBrush",
        OutputTone.Error => "ErrorBrush", _ => "TextBrush"
    };
    private readonly Queue<OutputEntry> executionOutput=[];
    private Window? outputWindow;
    private Action? redrawOutput;
    private bool outputRefreshQueued;
    private const int OutputLimit=2000;

    private void AppendOutput(string message,bool warning) =>
        AppendOutput(message,warning ? OutputTone.Error : OutputTone.Info);
    private void AppendOutput(string message,OutputTone tone) =>
        AppendOutput(new OutputEntry(DateTime.Now,message,tone));
    private void AppendOutput(OutputEntry entry)
    {
        executionOutput.Enqueue(entry);
        if(executionOutput.Count>OutputLimit)executionOutput.Dequeue();
        if(redrawOutput==null || outputRefreshQueued)return;
        outputRefreshQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            outputRefreshQueued=false;
            redrawOutput?.Invoke();
        }));
    }

    private void ShowExecutionOutput()
    {
        if(outputWindow!=null)
        {
            if(outputWindow.WindowState==WindowState.Minimized)outputWindow.WindowState=WindowState.Normal;
            outputWindow.Activate();return;
        }
        var view=BuildOutputPanel(out var refresh);
        var window=new Window
        {
            Owner=this,ShowActivated=captureDirectory==null,Title="造梦行囊 · 运行输出",Width=Math.Min(830,SystemParameters.WorkArea.Width),
            Height=Math.Min(590,SystemParameters.WorkArea.Height),MinWidth=520,MinHeight=320,Content=view,
            Icon=new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico")),
            UseLayoutRounding=true,SnapsToDevicePixels=true,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily
        };
        window.SetResourceReference(BackgroundProperty,"CanvasBrush");
        window.SetResourceReference(ForegroundProperty,"TextBrush");
        outputWindow=window;redrawOutput=refresh;
        window.PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape) { e.Handled=true;window.Close(); }
        };
        window.Closed+=(_,_)=>{outputWindow=null;redrawOutput=null;};
        window.Show();
        refresh();
    }

    private FrameworkElement BuildOutputPanel(out Action refresh)
    {
        var layout = new DockPanel();
        var bar=new DockPanel { Margin=new(0,0,0,12) };
        var title=Text("运行输出",17,true);
        title.VerticalAlignment=VerticalAlignment.Center;
        title.Margin=new(0,0,16,0);
        bar.Children.Add(title);
        var warnings=new CheckBox {Content="只看提示和异常",VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
        var follow=new CheckBox {Content="跟随最新",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
        DockPanel.SetDock(follow,Dock.Right);bar.Children.Add(follow);
        DockPanel.SetDock(warnings,Dock.Right);bar.Children.Add(warnings);
        var search=new TextBox { Tag="搜索任务、奖励或停止原因",MaxLength=96 };
        AutomationProperties.SetName(search,"搜索运行输出");
        bar.Children.Add(search);
        DockPanel.SetDock(bar,Dock.Top);layout.Children.Add(bar);
        var footer=new DockPanel { Margin=new(0,10,0,0) };
        var close=Button("关闭输出",()=>Window.GetWindow(layout)?.Close());
        close.ToolTip="Esc 关闭输出窗口，执行中的任务继续运行";
        close.Margin=new(10,0,0,0);
        DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
        var count=HelpText("");count.VerticalAlignment=VerticalAlignment.Center;
        footer.Children.Add(count);
        DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);
        var log=new RichTextBox(new FlowDocument { PagePadding=new(0), LineHeight=19 })
        {
            IsReadOnly=true,IsUndoEnabled=false,AcceptsReturn=true,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Top,Padding=new(12),MinHeight=100,
            FontFamily=Resource<FontFamily>("MonoFont"),FontSize=12.5,
            Background=Brushes.Transparent,BorderBrush=Brushes.Transparent
        };
        AutomationProperties.SetName(log,"运行输出内容");
        var viewport = Callout(log, "CardBrush");
        viewport.Padding = new(0);
        viewport.CornerRadius = new(8);
        layout.Children.Add(viewport);
        // Keep existing paragraphs (and selection) on append. Rebuild only
        // after a filter change, advancing the head when the queue rolls over.
        var drawn=new Queue<OutputEntry>();
        (string Query,bool Alerts)? filter=null;
        void Draw()
        {
            var current=(Query:search.Text.Trim(), Alerts:warnings.IsChecked==true);
            var visible=executionOutput.Where(e=>(!current.Alerts || e.Tone is OutputTone.Review or OutputTone.Error) &&
                e.Message.Contains(current.Query,StringComparison.OrdinalIgnoreCase)).ToArray();
            double offset=log.VerticalOffset;
            var blocks=log.Document.Blocks;
            if(filter!=current)
            {
                blocks.Clear(); drawn.Clear(); filter=current;
            }
            while(drawn.Count>0 && (visible.Length==0 || !ReferenceEquals(drawn.Peek(),visible[0])))
            {
                blocks.Remove(blocks.FirstBlock!);
                drawn.Dequeue();
            }
            for(int i=drawn.Count;i<visible.Length;i++)
            {
                var e=visible[i];
                var label=e.Tone switch {
                    OutputTone.Success=>"[成功]  ", OutputTone.Review=>"[提示]  ",
                    OutputTone.Error=>"[异常]  ", _=>""
                };
                var line=new Paragraph(new Run($"{e.Time:HH:mm:ss}  "+label+e.Message)) { Margin=new(0,0,0,12) };
                line.SetResourceReference(TextElement.ForegroundProperty, OutputBrush(e.Tone));
                blocks.Add(line);
                drawn.Enqueue(e);
            }
            if(follow.IsChecked==true)log.ScrollToEnd();
            else log.ScrollToVerticalOffset(offset);
            count.Text=$"显示 {visible.Length:N0} / {executionOutput.Count:N0} 条   ·   本次运行保留最近 {OutputLimit:N0} 条，选中文字可按 Ctrl+C 复制";
        }
        search.TextChanged+=(_,_)=>Draw();
        warnings.Checked+=(_,_)=>Draw();warnings.Unchecked+=(_,_)=>Draw();
        follow.Checked+=(_,_)=>Draw();
        refresh=Draw;Draw();
        var frame = Callout(layout, "CanvasBrush", "TopHighlightBrush");
        frame.Padding = new(18, 16, 18, 16);
        frame.CornerRadius = new(0);
        return frame;
    }
}
