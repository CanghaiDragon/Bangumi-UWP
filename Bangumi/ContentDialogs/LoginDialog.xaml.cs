using Bangumi.Networking;
using Bangumi.Helper;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;

namespace Bangumi.ContentDialogs
{
    public sealed partial class LoginDialog : ContentDialog
    {
        private CancellationTokenSource _operationCancellation;
        private BangumiWebLoginFlow _loginFlow;

        public event EventHandler LoginCompleted;

        public LoginDialog()
        {
            InitializeComponent();
            Bangumi.Views.TimelineDialogStyle.Apply(this);
            EchToggle.IsOn = SelectedNetworkTransport.IsEchEnabled;
#if BANGUMI_ECH_SUPPORTED
            EchToggle.IsEnabled = true;
#else
            EchToggle.IsEnabled = false;
#endif
            UpdateModeText();
            Loaded += ContentDialog_Loaded;
        }

        private void EchToggle_Toggled(object sender, RoutedEventArgs e)
        {
            var enabled = EchToggle.IsOn;
#if BANGUMI_ECH_SUPPORTED
            if (SettingHelper.UseEchForBangumiNetwork == enabled) return;
            SettingHelper.UseEchForBangumiNetwork = enabled;
            _loginFlow = null;
            CaptchaImageControl.Source = null;
            CaptchaTextBox.Text = string.Empty;
            UpdateModeText();
            if (StatusText != null)
                SetStatus("网络路径已切换，请重新获取验证码。");
#endif
        }

        private async void ContentDialog_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateModeText();
            await BangumiWebSession.Current.LoadAsync();
            SetStatus(BangumiWebSession.Current.IsLoggedIn
                ? "已保存网站登录会话。"
                : "尚未保存网站登录会话。");
        }

        private void ContentDialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
        {
            _operationCancellation?.Cancel();
        }

        private void UpdateModeText()
        {
            ModeText.Text = "当前网络路径：" + (SelectedNetworkTransport.IsEchEnabled ? "ECH" : "System");
        }

        private async void LoadCaptchaButton_Click(object sender, RoutedEventArgs e)
        {
            await RunOperationAsync(async cancellationToken =>
            {
                SetStatus("正在获取验证码…");
                _loginFlow = new BangumiWebLoginFlow();
                var image = await _loginFlow.InitializeAsync(cancellationToken);
                await ShowCaptchaAsync(image);
                SetStatus("验证码已加载，请填写后登录。");
            });
        }

        private async void RefreshCaptchaButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginFlow == null)
            {
                SetStatus("请先获取验证码。");
                return;
            }
            await RunOperationAsync(async cancellationToken =>
            {
                var image = await _loginFlow.RefreshCaptchaAsync(cancellationToken);
                await ShowCaptchaAsync(image);
                CaptchaTextBox.Text = string.Empty;
                SetStatus("验证码已刷新。");
            });
        }

        private async void SubmitLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginFlow == null)
            {
                SetStatus("请先获取验证码。");
                return;
            }

            var account = AccountTextBox.Text?.Trim();
            var password = PasswordInput.Password;
            var captcha = CaptchaTextBox.Text?.Trim();
            var succeeded = false;
            await RunOperationAsync(async cancellationToken =>
            {
                SetStatus("正在登录并授权…");
                await _loginFlow.LoginAsync(account, password, captcha, cancellationToken, SetStatus);
                PasswordInput.Password = string.Empty;
                _loginFlow = null;
                succeeded = true;
                SetStatus("登录成功，网站会话和 API 授权已保存。");
                if (MainPage.RootPage != null)
                    await MainPage.RootPage.OnIntegratedLoginCompletedAsync();
                LoginCompleted?.Invoke(this, EventArgs.Empty);
            });

            if (succeeded) Hide();
        }

        private async void ClearSessionButton_Click(object sender, RoutedEventArgs e)
        {
            await RunOperationAsync(async cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                await BangumiWebSession.Current.ClearAsync();
                _loginFlow = null;
                CaptchaImageControl.Source = null;
                CaptchaTextBox.Text = string.Empty;
                PasswordInput.Password = string.Empty;
                SetStatus("网站登录会话已清除。");
            });
        }

        private async Task RunOperationAsync(Func<CancellationToken, Task> operation)
        {
            if (_operationCancellation != null) return;
            var cancellation = new CancellationTokenSource();
            _operationCancellation = cancellation;
            SetBusy(true);
            UpdateModeText();
            var mode = SelectedNetworkTransport.IsEchEnabled ? "ECH" : "System";
            try
            {
                await operation(cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                SetStatus("操作已取消。");
            }
            catch (Exception ex)
            {
                SetStatus("登录失败：" + ex.Message);
                LogLoginFailure(mode, _loginFlow?.DiagnosticStage ?? "dialog", ex);
            }
            finally
            {
                if (ReferenceEquals(_operationCancellation, cancellation))
                {
                    cancellation.Dispose();
                    _operationCancellation = null;
                    SetBusy(false);
                }
            }
        }

        [System.Diagnostics.Conditional("BANGUMI_DEBUG_OUTPUT")]
        private static void LogLoginFailure(string mode, string stage, Exception exception)
        {
            var depth = 0;
            for (var current = exception; current != null && depth < 4; current = current.InnerException, depth++)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Bangumi.WebLogin] FAILURE mode={mode} stage={stage} depth={depth} type={current.GetType().FullName} hresult=0x{current.HResult:X8}");
                var frames = new System.Diagnostics.StackTrace(current, false).GetFrames();
                if (frames == null) continue;
                for (var i = 0; i < frames.Length && i < 12; i++)
                {
                    var method = frames[i].GetMethod();
                    if (method == null) continue;
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Bangumi.WebLogin] FRAME depth={depth} index={i} method={method.DeclaringType?.FullName}.{method.Name}");
                }
            }
        }

        private void SetBusy(bool busy)
        {
            Progress.IsActive = busy;
            LoadCaptchaButton.IsEnabled = !busy;
            RefreshCaptchaButton.IsEnabled = !busy && _loginFlow != null;
            SubmitLoginButton.IsEnabled = !busy && _loginFlow != null;
            ClearSessionButton.IsEnabled = !busy;
            EchToggle.IsEnabled = !busy && IsEchToggleSupported;
            IsSecondaryButtonEnabled = !busy;
        }

        private static bool IsEchToggleSupported
        {
            get
            {
#if BANGUMI_ECH_SUPPORTED
                return true;
#else
                return false;
#endif
            }
        }

        private async Task ShowCaptchaAsync(byte[] bytes)
        {
            using (var stream = new InMemoryRandomAccessStream())
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
                stream.Seek(0);
                var image = new BitmapImage();
                await image.SetSourceAsync(stream);
                CaptchaImageControl.Source = image;
            }
        }

        private void SetStatus(string message)
        {
            StatusText.Text = message ?? string.Empty;
        }
    }
}
