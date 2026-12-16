namespace Bangumi.Common
{
    internal static class Constants
    {
        public const string UnauthorizedImgUri = "ms-appx:///Assets/resource/err_401.png";
        public const string NotFoundImgUri = "ms-appx:///Assets/resource/err_404.png";
        public const string EmptyImgUri = "ms-appx:///Assets/resource/empty.png";
        public const string NoAvatarImgUri = "ms-appx:///Assets/resource/akkarin.jpg";
        public const string WelcomeImgUri = "ms-appx:///Assets/resource/welcome.png";
        // 将自己申请的应用相关信息填入，Bangumi 开发者平台： https://bgm.tv/dev/app
        public const string ClientId = "bgm79896b1fb2ed82abf";
        public const string ClientSecret = "03d37058bac10ed3b957a7ae73296bc5";
        public const string RedirectUrl = "canghaidragon-bangumi://authorize";

        public const string RefreshTokenTask = "RefreshTokenTask";
        public const string ToastBackgroundTask = "ToastBackgroundTask";
        public const string LiveTileBackgroundTask = "LiveTileBackgroundTask";
    }
}
