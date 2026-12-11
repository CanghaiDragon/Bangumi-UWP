using Bangumi.Networking;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class LoginTransportProbePage : Page
    {
        private CancellationTokenSource _operationCancellation;
        private BangumiWebLoginFlow _loginFlow;

        public LoginTransportProbePage()
        {
            InitializeComponent();
            UpdateModeText();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            UpdateModeText();
            await BangumiWebSession.Current.LoadAsync();
            Append(BangumiWebSession.Current.IsLoggedIn
                ? "已保存网站会话（Cookie 值不会显示）。"
                : "尚未保存网站登录会话。");
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _operationCancellation?.Cancel();
            base.OnNavigatedFrom(e);
        }

        private void UpdateModeText()
        {
            ModeText.Text = "当前网络路径：" + (SelectedNetworkTransport.IsEchEnabled ? "ECH" : "System");
        }

        private async void LoadCaptchaButton_Click(object sender, RoutedEventArgs e)
        {
            await RunOperationAsync(async cancellationToken =>
            {
                Append("开始初始化登录会话和获取验证码。");
                _loginFlow = new BangumiWebLoginFlow();
                var image = await _loginFlow.InitializeAsync(cancellationToken);
                await ShowCaptchaAsync(image);
                RefreshCaptchaButton.IsEnabled = true;
                SubmitLoginButton.IsEnabled = true;
                Append("验证码已加载。请填写账号、密码和验证码后提交。");
            });
        }

        private async void RefreshCaptchaButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginFlow == null)
            {
                Append("请先获取验证码。");
                return;
            }
            await RunOperationAsync(async cancellationToken =>
            {
                var image = await _loginFlow.RefreshCaptchaAsync(cancellationToken);
                await ShowCaptchaAsync(image);
                CaptchaTextBox.Text = string.Empty;
                Append("验证码已刷新。");
            });
        }

        private async void SubmitLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginFlow == null)
            {
                Append("请先获取验证码。");
                return;
            }
            var account = AccountTextBox.Text?.Trim();
            var password = PasswordInput.Password;
            var captcha = CaptchaTextBox.Text?.Trim();
            await RunOperationAsync(async cancellationToken =>
            {
                Append("正在提交登录表单。");
                await _loginFlow.LoginAsync(account, password, captcha, cancellationToken, Append);
                PasswordInput.Password = string.Empty;
                _loginFlow = null;
                RefreshCaptchaButton.IsEnabled = false;
                SubmitLoginButton.IsEnabled = false;
                Append("集成登录完成。OAuth API 登录状态已启用。");
                if (MainPage.RootPage != null)
                    await MainPage.RootPage.OnIntegratedLoginCompletedAsync();
            });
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
                RefreshCaptchaButton.IsEnabled = false;
                SubmitLoginButton.IsEnabled = false;
                Append("已清除网站 Cookie 会话。");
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
                Append("操作已取消。");
            }
            catch (Exception ex)
            {
                Append("操作失败：" + ex.Message);
                System.Diagnostics.Debug.WriteLine("[Bangumi.WebLogin] FAILURE mode=" + mode + " exception=" + ex.GetType().Name);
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

        private void SetBusy(bool busy)
        {
            Progress.IsActive = busy;
            LoadCaptchaButton.IsEnabled = !busy;
            RefreshCaptchaButton.IsEnabled = !busy && _loginFlow != null;
            SubmitLoginButton.IsEnabled = !busy && _loginFlow != null;
            ClearSessionButton.IsEnabled = !busy;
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

        private void Append(string message)
        {
            ResultText.Text += (string.IsNullOrEmpty(ResultText.Text) ? string.Empty : Environment.NewLine) + message;
        }
    }
}
