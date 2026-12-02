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
        private static readonly string KeyPrefix = GetKeyPrefix(Application.dataPath);

        internal static string GetKey(string key) => KeyPrefix + key;

        internal static string GetKeyPrefix(string assetsPath)
        {
            var root = Path.GetFullPath(Path.Combine(assetsPath, "..")).Replace('\\', '/');
            if (Path.DirectorySeparatorChar == '\\')
                root = root.ToUpperInvariant();

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(root));
            return "MCPForUnity.Project." + BitConverter.ToString(hash, 0, 16).Replace("-", "") + ".";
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
