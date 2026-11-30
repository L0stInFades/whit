using Microsoft.Web.WebView2.Core;

namespace Whit;

sealed class PrivacyCoordinator(Store store, BrowserPreferences preferences)
{
    internal bool Clearing { get; private set; }
    internal int DataGeneration { get; private set; }

    internal void ApplyTracking(CoreWebView2Profile profile) =>
        profile.PreferredTrackingPreventionLevel = preferences.Strict
            ? CoreWebView2TrackingPreventionLevel.Strict : CoreWebView2TrackingPreventionLevel.Balanced;

    internal static void HandlePermission(CoreWebView2PermissionRequestedEventArgs request, bool isPrivate, bool closed)
    {
        if (isPrivate || closed) request.SavesInProfile = false;
        if (closed) request.State = CoreWebView2PermissionState.Deny;
    }

    internal async Task<bool> ClearBrowsing(Func<Task<CoreWebView2Profile?>> regularProfile,
        Action clearTransientData, Func<Action, bool> save)
    {
        if (Clearing) return false;
        Clearing = true;
        DataGeneration++;
        try
        {
            if (await regularProfile() is not { } profile) return false;
            await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory |
                CoreWebView2BrowsingDataKinds.DownloadHistory | CoreWebView2BrowsingDataKinds.DiskCache |
                CoreWebView2BrowsingDataKinds.AllSite);
            clearTransientData();
            return save(store.ClearHistory);
        }
        finally { Clearing = false; }
    }

    internal static async Task ResetPermissions(CoreWebView2Profile profile, string? origin = null)
    {
        foreach (var setting in await profile.GetNonDefaultPermissionSettingsAsync())
            if (origin is null || string.Equals(origin, setting.PermissionOrigin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                await profile.SetPermissionStateAsync(setting.PermissionKind, setting.PermissionOrigin, CoreWebView2PermissionState.Default);
    }
}
