using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MCPForUnity.Editor.Constants;
using UnityEditor;
using UnityEngine;

namespace MCPForUnity.Editor.Helpers
{
    // Keep machine-local endpoints out of version control while separating Unity projects
    // (including worktrees and different projects with the same folder name).
    internal static class ProjectHttpPrefs
    {
        internal const string DefaultServerName = "unityMCP";
        private static readonly string ProjectHashHex = ComputeProjectHashHex(Application.dataPath);
        private static readonly string KeyPrefix = "MCPForUnity.Project." + ProjectHashHex + ".";

        internal static string GetKey(string key) => KeyPrefix + key;

        internal static string GetShortProjectHash() => ProjectHashHex.Length >= 4 ? ProjectHashHex.Substring(0, 4).ToLowerInvariant() : "proj";

        internal static string GetKeyPrefix(string assetsPath)
        {
            return "MCPForUnity.Project." + ComputeProjectHashHex(assetsPath) + ".";
        }

        private static string ComputeProjectHashHex(string assetsPath)
        {
            var root = Path.GetFullPath(Path.Combine(assetsPath, "..")).Replace('\\', '/');
            if (Path.DirectorySeparatorChar == '\\')
                root = root.ToUpperInvariant();

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(root));
            return BitConverter.ToString(hash, 0, 16).Replace("-", "");
        }

        internal static bool UseProjectServerName
        {
            get => EditorPrefs.GetBool(GetKey(EditorPrefKeys.UseProjectServerName), false);
            set => EditorPrefs.SetBool(GetKey(EditorPrefKeys.UseProjectServerName), value);
        }

        internal static string GetDefaultProjectServerName()
        {
            string projectName = null;
            try
            {
                projectName = ProjectIdentityUtility.GetProjectName();
            }
            catch { }

            if (string.IsNullOrWhiteSpace(projectName))
            {
                try
                {
                    var root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
                    projectName = Path.GetFileName(root.TrimEnd('\\', '/'));
                }
                catch { }
            }

            string slug = SanitizeSlug(projectName);
            if (string.IsNullOrEmpty(slug))
            {
                slug = "project_" + GetShortProjectHash();
            }

            const int maxSlugLen = 40;
            if (slug.Length > maxSlugLen)
            {
                slug = slug.Substring(0, maxSlugLen).TrimEnd('_');
            }

            return "unity_" + slug;
        }

        internal static string SanitizeServerName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return GetDefaultProjectServerName();

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, DefaultServerName, StringComparison.OrdinalIgnoreCase))
                return DefaultServerName;

            var sb = new StringBuilder(trimmed.Length);
            bool prevUnderscore = false;
            foreach (char c in trimmed)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                {
                    sb.Append(c);
                    prevUnderscore = (c == '_');
                }
                else if (!prevUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            }

            string cleaned = sb.ToString().Trim('_', '-');
            if (string.IsNullOrEmpty(cleaned))
                return GetDefaultProjectServerName();

            if (cleaned.Length > 48)
                cleaned = cleaned.Substring(0, 48).TrimEnd('_', '-');

            return cleaned;
        }

        private static string SanitizeSlug(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            var sb = new StringBuilder(raw.Length);
            bool prevUnderscore = false;
            foreach (char c in raw.Trim())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                    prevUnderscore = false;
                }
                else if (c >= 'A' && c <= 'Z')
                {
                    sb.Append(char.ToLowerInvariant(c));
                    prevUnderscore = false;
                }
                else if (!prevUnderscore && sb.Length > 0)
                {
                    sb.Append('_');
                    prevUnderscore = true;
                }
            }

            return sb.ToString().Trim('_');
        }

        internal static string GetProjectServerName()
        {
            var key = GetKey(EditorPrefKeys.ProjectServerName);
            string stored = EditorPrefs.GetString(key, string.Empty);
            if (string.IsNullOrWhiteSpace(stored))
            {
                return GetDefaultProjectServerName();
            }
            return SanitizeServerName(stored);
        }

        internal static void SetProjectServerName(string value)
        {
            string sanitized = SanitizeServerName(value);
            EditorPrefs.SetString(GetKey(EditorPrefKeys.ProjectServerName), sanitized);
        }

        internal static string GetActiveServerName()
        {
            if (!UseProjectServerName)
                return DefaultServerName;
            return GetProjectServerName();
        }

        internal static string GetLocalUrl(string defaultValue)
        {
            var key = GetKey(EditorPrefKeys.HttpBaseUrl);
            if (!EditorPrefs.HasKey(key))
                EditorPrefs.SetString(key, EditorPrefs.GetString(EditorPrefKeys.HttpBaseUrl, defaultValue));
            return EditorPrefs.GetString(key, defaultValue);
        }

        internal static void SetLocalUrl(string value) =>
            EditorPrefs.SetString(GetKey(EditorPrefKeys.HttpBaseUrl), value);

        internal static bool AutoStartOnLoad
        {
            get
            {
                var key = GetKey(EditorPrefKeys.AutoStartOnLoad);
                if (!EditorPrefs.HasKey(key))
                    EditorPrefs.SetBool(key, EditorPrefs.GetBool(EditorPrefKeys.AutoStartOnLoad, false));
                return EditorPrefs.GetBool(key, false);
            }
            set => EditorPrefs.SetBool(GetKey(EditorPrefKeys.AutoStartOnLoad), value);
        }
    }
}
