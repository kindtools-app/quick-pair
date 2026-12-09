using Kindtools.Common;

namespace DeviceTray.Core;

/// <summary>Public addresses shown in the app (About window, update notice). Brand-wide ones come from <see cref="KindtoolsLinks"/>.</summary>
public static class AppLinks
{
    public const string Publisher = KindtoolsLinks.Publisher;
    public const string Website = KindtoolsLinks.Website;
    public const string Support = KindtoolsLinks.Support;
    public const string LicenseName = KindtoolsLinks.LicenseName;

    /// <summary>Repository name in the Kindtools organization (releases, issues, update check).</summary>
    public const string RepositoryName = "quick-pair";

    public static string Repository => KindtoolsLinks.Repository(RepositoryName);

    public static string Issues => KindtoolsLinks.Issues(RepositoryName);

    public static string Releases => KindtoolsLinks.Releases(RepositoryName);
}
