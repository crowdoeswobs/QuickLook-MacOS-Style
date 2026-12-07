// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using Newtonsoft.Json;
using QuickLook.Common.Helpers;
using QuickLook.Controls;
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;

namespace QuickLook.Helpers;

internal class Updater
{
    // This fork checks its own GitHub repository for releases.
    private const string ReleasesApi = "https://api.github.com/repos/crowdoeswobs/QuickLook-MacOS-Style/releases";
    private const string ReleasesPage = "https://github.com/crowdoeswobs/QuickLook-MacOS-Style/releases";

    // Guards against starting a second download/install while one is already in progress.
    private static bool _updating;

    // "silent" indicates whether this check was automatic/background.
    // When "silent" is true, do not open or invoke UI that shows
    // the full markdown release notes. Only show detailed release
    // notes when the check is user-initiated (silent == false).
    public static void CheckForUpdates(bool silent = false)
    {
        if (App.IsUWP)
        {
            if (!silent)
                Process.Start("ms-windows-store://pdp/?productid=9NV4BS3L1H4S");

            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                dynamic json;
                try
                {
                    json = DownloadJson(ReleasesApi + "/latest");
                }
                catch (WebException we) when ((we.Response as HttpWebResponse)?.StatusCode == HttpStatusCode.NotFound)
                {
                    // The repository is reachable but has no published release yet.
                    // Treat this as "up to date" so the check still confirms it talks
                    // to the right GitHub page instead of surfacing a scary error.
                    if (!silent)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                            TrayIconManager.ShowNotification(string.Empty,
                                TranslationHelper.Get("Update_NoUpdate")));
                    }
                    return;
                }

                var nVersion = (string)json["tag_name"];

                if (!TryParseVersion(nVersion, out var remoteVersion)
                    || remoteVersion <= GetRunningVersion())
                {
                    if (!silent)
                    {
                        Application.Current.Dispatcher.Invoke(() =>
                            TrayIconManager.ShowNotification(string.Empty,
                                TranslationHelper.Get("Update_NoUpdate")));
                    }
                    return;
                }

                // A newer version exists. A manual check installs it straight away; a silent
                // background check surfaces a notification the user clicks to start the same
                // one-click download-and-install.
                if (silent)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                        TrayIconManager.ShowNotification(string.Empty,
                            string.Format(TranslationHelper.Get("Update_Found"), nVersion),
                            timeout: 20000,
                            clickEvent: () => DownloadAndInstall(json, nVersion)));
                }
                else
                {
                    DownloadAndInstall(json, nVersion);
                }
            }
            catch (Exception e)
            {
                Debug.WriteLine(e.Message);
                Application.Current.Dispatcher.Invoke(
                    () => TrayIconManager.ShowNotification(string.Empty,
                        string.Format(TranslationHelper.Get("Update_Error"), e.Message)));
            }
        });
    }

    /// <summary>
    /// Downloads the release's .msi installer and runs it. Safe to call from the UI thread:
    /// the network work runs on a background task. Falls back to opening the releases page if
    /// the release has no .msi asset or anything fails.
    /// </summary>
    private static void DownloadAndInstall(dynamic latestRelease, string nVersion)
    {
        if (_updating)
            return;
        _updating = true;

        _ = Task.Run(() =>
        {
            try
            {
                string msiUrl = null;
                string msiName = null;
                foreach (var asset in latestRelease["assets"])
                {
                    var name = (string)asset["name"];
                    if (name != null && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                    {
                        msiUrl = (string)asset["browser_download_url"];
                        msiName = name;
                        break;
                    }
                }

                // No installer attached — fall back to the download page.
                if (msiUrl == null)
                {
                    _updating = false;
                    Application.Current.Dispatcher.Invoke(() =>
                        TrayIconManager.ShowNotification(string.Empty,
                            string.Format(TranslationHelper.Get("Update_Found"), nVersion),
                            clickEvent: () => Process.Start(ReleasesPage + "/latest")));
                    return;
                }

                // Let the user know an update is being applied (reuses the existing string).
                Application.Current.Dispatcher.Invoke(() =>
                    TrayIconManager.ShowNotification(string.Empty,
                        string.Format(TranslationHelper.Get("Update_Found"), nVersion)));

                var msiPath = Path.Combine(Path.GetTempPath(), msiName);
                using (var web = new WebClientEx(10 * 60 * 1000)
                {
                    Proxy = WebRequest.DefaultWebProxy,
                    Credentials = CredentialCache.DefaultCredentials,
                })
                {
                    web.Headers.Add(HttpRequestHeader.UserAgent, "curl/8.20.0");
                    web.DownloadFile(msiUrl, msiPath);
                }

                InstallAndRestart(msiPath);
            }
            catch (Exception e)
            {
                _updating = false;
                Debug.WriteLine(e.Message);
                Application.Current.Dispatcher.Invoke(
                    () => TrayIconManager.ShowNotification(string.Empty,
                        string.Format(TranslationHelper.Get("Update_Error"), e.Message),
                        clickEvent: () => Process.Start(ReleasesPage + "/latest")));
            }
        });
    }

    /// <summary>
    /// Runs the downloaded per-user installer (no UAC) and relaunches QuickLook. QuickLook is
    /// closed first so its files unlock for the MajorUpgrade, then the freshly installed build
    /// is started again. The installer shows a progress bar but needs no clicks.
    /// </summary>
    private static void InstallAndRestart(string msiPath)
    {
        string exe = null;
        try { exe = Process.GetCurrentProcess().MainModule?.FileName; }
        catch { /* MainModule can be inaccessible; relaunch is then skipped */ }

        var relaunch = string.IsNullOrEmpty(exe) ? string.Empty : $"& start \"\" \"{exe}\" ";

        // Close any running QuickLook, wait briefly for the file locks to clear, upgrade in
        // place, then relaunch. This cmd process is detached, so it survives taskkill.
        var args = $"/c taskkill /im QuickLook.exe /f >nul 2>&1 & ping -n 3 127.0.0.1 >nul "
                 + $"& msiexec /i \"{msiPath}\" /passive {relaunch}";

        Process.Start(new ProcessStartInfo("cmd.exe", args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WindowStyle = ProcessWindowStyle.Hidden,
        });

        Application.Current.Dispatcher.Invoke(() => Application.Current.Shutdown());
    }

    private static bool TryParseVersion(string tag, out Version version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        var s = tag.Trim();

        // Releases are tagged with the fork version (e.g. "v1.2"), while the running build
        // reports it as the suffix of its informational version ("4.6.0.0_1.2"). Take the
        // part after the last underscore so both sides compare on the fork version, not on
        // QuickLook's (constant) base version.
        var underscore = s.LastIndexOf('_');
        if (underscore >= 0)
            s = s.Substring(underscore + 1);

        // Tags are often prefixed with "v" (e.g. "v1.2"); strip it before parsing.
        return Version.TryParse(s.TrimStart('v', 'V'), out version);
    }

    /// <summary>
    /// The running build's fork version — the part after "_" in its informational version
    /// (e.g. 1.2 from "4.6.0.0_1.2") — falling back to the plain assembly version if that
    /// attribute is missing or unparseable.
    /// </summary>
    private static Version GetRunningVersion()
    {
        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        return TryParseVersion(info, out var v)
            ? v
            : Assembly.GetExecutingAssembly().GetName().Version;
    }

    private static dynamic DownloadJson(string url)
    {
        var web = new WebClientEx(15 * 1000)
        {
            Proxy = WebRequest.DefaultWebProxy,
            Credentials = CredentialCache.DefaultCredentials
        };
        web.Headers.Add(HttpRequestHeader.UserAgent, "curl/8.20.0");

        var response = web.DownloadDataStream(url);
        var json = JsonConvert.DeserializeObject<dynamic>(new StreamReader(response).ReadToEnd());
        return json;
    }
}
