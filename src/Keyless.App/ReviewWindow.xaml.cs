using System.Windows;
using System.Windows.Controls;
using Keyless.Core;

namespace Keyless.App;

public partial class ReviewWindow : Window
{
    private readonly string _original;
    private Layout _layout;
    private readonly OnlinePolish? _online;
    private readonly WritingStyle _style;
    private CancellationTokenSource? _request;

    internal ReviewWindow(string raw, string current, OnlinePolish? online, WritingStyle style)
    {
        InitializeComponent();
        _online = online;
        _style = style;
        if (online != null)
        {
            Cloud.Content = "发送草稿至 " + online.Name;
            Cloud.Visibility = Visibility.Visible;
        }
        SourceText.Text = raw;
        _original = current;
        Correct(this, new RoutedEventArgs());
        Closed += (_, _) => _request?.Cancel();
    }

    private void Correct(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
        _layout = Layout.Paragraphs;
        Draft.Text = Revision.Correct(_original);
        Status.Text = Draft.Text == _original ? "草稿沿用当前预览。选择格式会从当前预览重新整理。" :
            "已整理明确的改口，请核对日期和原意。";
    }

    private void Arrange(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
        _layout = Enum.Parse<Layout>((string)((Button)sender).Tag);
        Draft.Text = Polish.Arrange(_original, _layout);
        Status.Text = "请核对内容。应用后只更新无键中的文字。";
    }

    private async void Generate(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Draft.Text)) return;
        using var request = new CancellationTokenSource();
        _request = request;
        bool cloud = sender == Cloud && _online != null;
        ApplyDraft.IsEnabled = Cloud.IsEnabled = Ai.IsEnabled = false;
        Draft.IsReadOnly = true;
        Status.Text = cloud ? $"正在使用 {_online!.Name} 整理，关闭窗口可取消。" : "正在本机润色，关闭窗口可取消。";
        try
        {
            var result = cloud ? await _online!.GenerateAsync(Draft.Text, _layout, _style, request.Token) :
                await LocalPolish.GenerateAsync(Draft.Text, _layout, request.Token);
            if (request.IsCancellationRequested) return;
            if (!Polish.PreservesDetails(Draft.Text, result))
            {
                Status.Text = "AI 改动了数字、时间、否定词或术语，已保留原草稿。";
                return;
            }
            Draft.Text = result;
            Status.Text = "AI 可能改错，请核对姓名、数字、日期和否定词。";
        }
        catch (Exception)
        {
            if (!request.IsCancellationRequested)
                Status.Text = cloud ? "已保留草稿。请检查密钥、额度、网络或草稿长度（最多 8000 字）。" :
                    "未获得完整结果，已保留草稿。请检查本机 llama-server（127.0.0.1:8080）。";
        }
        finally
        {
            _request = null;
            Draft.IsReadOnly = false;
            ApplyDraft.IsEnabled = Cloud.IsEnabled = Ai.IsEnabled = true;
        }
    }

    private void UseRaw(object sender, RoutedEventArgs e)
    {
        _request?.Cancel();
        Draft.Text = SourceText.Text;
        Status.Text = "已还原识别原话。只影响本次预览。";
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
