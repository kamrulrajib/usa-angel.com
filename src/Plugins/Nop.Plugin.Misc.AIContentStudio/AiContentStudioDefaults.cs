namespace Nop.Plugin.Misc.AIContentStudio;

public static class AiContentStudioDefaults
{
    public static string SystemName => "Misc.AIContentStudio";
    public static string NewsPluginSystemName => "Misc.News";
    public static string HttpClientName => "AIContentStudio";
    public static string ResearchHttpClientName => "AIContentStudio.Research";
    public static string UserAgent => "USAAngelContentStudio/1.0 (+https://usa-angel.com)";
    public static string MenuSystemName => "AI Content Studio";
    public static string ViewsPath => "~/Plugins/Misc.AIContentStudio/Views";

    public static class Permissions
    {
        public const string VIEW = "AIContentStudio.View";
        public const string MANAGE_CONTENT = "AIContentStudio.ManageContent";
        public const string PUBLISH = "AIContentStudio.Publish";
        public const string SETTINGS = "AIContentStudio.Settings";
    }

    public static class Routes
    {
        public const string Dashboard = "Plugin.Misc.AIContentStudio.Dashboard";
        public const string Topics = "Plugin.Misc.AIContentStudio.Topics";
        public const string Articles = "Plugin.Misc.AIContentStudio.Articles";
        public const string ArticleEdit = "Plugin.Misc.AIContentStudio.ArticleEdit";
        public const string Calendar = "Plugin.Misc.AIContentStudio.Calendar";
        public const string Sources = "Plugin.Misc.AIContentStudio.Sources";
        public const string Jobs = "Plugin.Misc.AIContentStudio.Jobs";
        public const string Analytics = "Plugin.Misc.AIContentStudio.Analytics";
        public const string Configure = "Plugin.Misc.AIContentStudio.Configure";
        public const string Track = "Plugin.Misc.AIContentStudio.Track";
    }
}
