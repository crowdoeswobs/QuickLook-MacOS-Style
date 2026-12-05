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

                // Only collect and show the detailed markdown release notes
                // when the update check is explicitly initiated by the user
                // (i.e. not a silent/automatic background check).
                if (!silent)
                    CollectAndShowReleaseNotes();

                Application.Current.Dispatcher.Invoke(() =>
                {
                    TrayIconManager.ShowNotification(string.Empty,
                        string.Format(TranslationHelper.Get("Update_Found"), nVersion),
                        timeout: 20000,
                        clickEvent: () =>
                            Process.Start(ReleasesPage + "/latest"));
                });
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

    private static void CollectAndShowReleaseNotes()
    {
        _ = Task.Run(() =>
        {
            try
            {
                var json = DownloadJson(ReleasesApi);

                var notes = "# A new version of QuickLook is available!\r\n";

                var count = 0;
                foreach (var item in json)
                {
                    notes += $"## {item["name"]}\r\n\r\n";
                    notes += item["body"] + "\r\n\r\n";

                    if (count++ > 10)
                        break;
                }

                var changeLogPath = Path.GetTempFileName() + ".md";
                File.WriteAllText(changeLogPath, notes);

                PipeServerManager.PostMessage(PipeMessages.Invoke, changeLogPath);
                PipeServerManager.PostMessage(PipeMessages.Forget);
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
