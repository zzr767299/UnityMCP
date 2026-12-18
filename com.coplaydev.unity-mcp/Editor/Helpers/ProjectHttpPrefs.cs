using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using MCPForUnity.Editor.Constants;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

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

    /// <summary>
    /// Lightweight Editor UI localization (Chinese / English) for MCP for Unity windows.
    /// Stores original English text per VisualElement via ConditionalWeakTable so switching
    /// between Chinese and English is lossless and never touches element.userData.
    /// </summary>
    public static class McpUiLocalization
    {
        public const string LangZh = "zh";
        public const string LangEn = "en";

        public static event Action OnLanguageChanged;

        private static readonly ConditionalWeakTable<VisualElement, string> OriginalTextMap = new();

        public static string Language
        {
            get
            {
                string stored = EditorPrefs.GetString(EditorPrefKeys.UiLanguage, LangZh);
                return string.Equals(stored, LangEn, StringComparison.OrdinalIgnoreCase) ? LangEn : LangZh;
            }
            set
            {
                string normalized = string.Equals(value, LangEn, StringComparison.OrdinalIgnoreCase) ? LangEn : LangZh;
                if (string.Equals(Language, normalized, StringComparison.OrdinalIgnoreCase))
                    return;
                EditorPrefs.SetString(EditorPrefKeys.UiLanguage, normalized);
                OnLanguageChanged?.Invoke();
            }
        }

        public static bool IsChinese => string.Equals(Language, LangZh, StringComparison.OrdinalIgnoreCase);

        public static void ToggleLanguage()
        {
            Language = IsChinese ? LangEn : LangZh;
        }

        private static readonly Dictionary<string, string> EnToZh = new(StringComparer.Ordinal)
        {
            // Main window tabs & header
            ["Connect"] = "连接",
            ["Tools"] = "工具",
            ["Resources"] = "资源",
            ["Generative"] = "AI 生成",
            ["Deps"] = "依赖",
            ["Advanced"] = "高级",

            // Server / Connection section
            ["Server"] = "服务端",
            ["Transport:"] = "传输模式:",
            ["HTTP URL:"] = "HTTP 地址:",
            ["API Key:"] = "API 密钥:",
            ["Get API Key"] = "获取密钥",
            ["Clear"] = "清除",
            ["Local Server:"] = "本地服务:",
            ["Start Server"] = "启动服务",
            ["Stop Server"] = "停止服务",
            ["Starting…"] = "启动中…",
            ["Starting..."] = "启动中...",
            ["Port In Use"] = "端口已占用",
            ["Unity Socket Port:"] = "Unity 通信端口:",
            ["Disconnected"] = "未连接",
            ["Connected"] = "已连接",
            ["Connecting..."] = "连接中...",
            ["Connecting…"] = "连接中…",
            ["Reconnecting..."] = "重连中...",
            ["Start"] = "启动",
            ["Stop"] = "停止",
            ["Start Session"] = "启动会话",
            ["End Session"] = "结束会话",
            ["No Session"] = "未连接会话",
            ["Resuming..."] = "恢复中...",
            ["Disconnect"] = "断开连接",
            ["Manual Server Launch"] = "手动启动服务",
            ["Use this command to launch the server manually:"] = "使用以下命令手动启动服务:",
            ["Copy"] = "复制",

            // Client configuration section
            ["Client Configuration"] = "客户端配置",
            ["Configure All Detected Clients"] = "一键配置所有已检测客户端",
            ["Project Server Name:"] = "项目服务名:",
            ["One-Click Project Setup (Auto Port & Name)"] = "按项目一键配置（自动端口与服务名）",
            ["Per-client setup"] = "单客户端配置",
            ["Client:"] = "客户端:",
            ["Not Configured"] = "未配置",
            ["Configured"] = "已配置",
            ["Running"] = "运行中",
            ["Incorrect Path"] = "路径不正确",
            ["Communication Error"] = "通信错误",
            ["No Response"] = "无响应",
            ["Unsupported OS"] = "不支持的系统",
            ["Missing MCPForUnity Config"] = "缺少 MCP 配置",
            ["Error"] = "错误",
            ["Version Mismatch"] = "版本不匹配",
            ["Transport Mismatch"] = "传输模式不匹配",
            ["Unknown"] = "未知",
            ["Checking..."] = "检测中...",
            ["Configuring..."] = "配置中...",
            ["Unregistering..."] = "取消注册中...",
            ["Configure"] = "配置",
            ["Unregister"] = "取消注册",
            ["Install Skills"] = "安装技能",
            ["Syncing..."] = "同步中...",
            ["Claude CLI Path:"] = "Claude CLI 路径:",
            ["Browse"] = "浏览",
            ["Client Project Dir:"] = "客户端项目目录:",
            ["Manual Configuration"] = "手动配置",
            ["Config Path:"] = "配置路径:",
            ["Open"] = "打开",
            ["Configuration:"] = "配置内容:",
            ["Installation Steps:"] = "安装步骤:",
            ["Configuration steps not available for this client."] = "该客户端暂无安装步骤说明。",

            // Tools & Resources sections
            ["Project-Scoped Tools:"] = "按项目隔离工具:",
            ["Discovering tools..."] = "正在扫描工具...",
            ["Enable All"] = "全部启用",
            ["Disable All"] = "全部禁用",
            ["Rescan"] = "重新扫描",
            ["Reconfigure Clients"] = "重新配置客户端",
            ["Changes apply after reconnecting or re-registering tools."] = "修改将在重新连接或重新注册工具后生效。",
            ["Discovering resources..."] = "正在扫描资源...",
            ["Changes apply after reconnecting or re-registering resources."] = "修改将在重新连接或重新注册资源后生效。",

            // Advanced & Validation sections
            ["Advanced Settings"] = "高级设置",
            ["Language:"] = "界面语言:",
            ["UVX Path:"] = "UVX 路径:",
            ["Server Source:"] = "服务端源码:",
            ["Select"] = "选择",
            ["Debug Logging:"] = "调试日志:",
            ["Log Record (Assets/mcp.log):"] = "记录日志 (Assets/mcp.log):",
            ["Server Health:"] = "服务健康状态:",
            ["Healthy"] = "健康",
            ["Unhealthy"] = "异常",
            ["Test"] = "测试",
            ["Auto-Start Server on Editor Load:"] = "打开编辑器时自动启动服务:",
            ["Force Fresh Install:"] = "强制重新安装:",
            ["Allow LAN Bind (HTTP Local):"] = "允许局域网绑定 (HTTP Local):",
            ["Allow Insecure Remote HTTP:"] = "允许不安全的远程 HTTP:",
            ["Screenshots Folder:"] = "截图保存目录:",
            ["Package Source:"] = "包源码路径:",
            ["Deploy"] = "部署",
            ["Restore"] = "恢复",
            ["Script Validation"] = "脚本校验",
            ["Validation Level:"] = "校验级别:",

            // Generative / AssetGen & Blender Bridge
            ["AI Asset Generation"] = "AI 资源生成",
            ["Enter your own provider API keys. Generation is triggered via MCP tools / CLI, not here. Keys are stored in your OS secure store (Keychain / Credential Manager / libsecret), never in the project."] = "在此填写各平台 API 密钥。实际生成由 MCP 工具 / CLI 触发，密钥仅保存在系统安全凭据库中，不会写入工程。",
            ["GLB import needs the glTFast package — install it from the Dependencies tab."] = "导入 GLB 需要 glTFast 包，请在「依赖」页签中安装。",
            ["Refresh"] = "刷新",
            ["Blender Bridge"] = "Blender 桥接",
            ["Talks directly to the BlenderMCP addon socket in a running Blender (N panel → Connect to MCP server). Powers the blender_bridge tool and Window → MCP for Unity → Blender Bridge. No API keys involved."] = "直接连接运行中 Blender 的 BlenderMCP 插件端口（N 面板 → Connect to MCP server），供 blender_bridge 工具使用，无需 API 密钥。",
            ["Addon Socket:"] = "插件端口:",
            ["Test Connection"] = "测试连接",
            ["blender-mcp Checkout (optional):"] = "blender-mcp 源码目录（可选）:",
            ["Only for blender-mcp addon developers: a local checkout enables Sync Addon and Check Updates. Import and screenshot work without it."] = "仅限 blender-mcp 插件开发者使用：配置本地源码目录后可使用同步插件与检查更新；导入和截图无需此项。",
            ["Blender Addons Dir:"] = "Blender 插件目录:",
            ["Sync Addon"] = "同步插件",
            ["Check Updates"] = "检查更新",
            ["Import Blender Selection (GLB)"] = "导入 Blender 选中模型 (GLB)",
            ["Preferences"] = "偏好设置",
            ["Default 3D Format:"] = "默认 3D 格式:",
            ["Output Root:"] = "输出根目录:",
            ["Auto-Normalize Imported Models:"] = "自动规范化导入模型:",

            // Dependencies & Common
            ["Dependencies"] = "依赖管理",
            ["Check Dependencies"] = "检查依赖",
            ["Install"] = "安装",
            ["Installed"] = "已安装",
            ["Not Installed"] = "未安装",
            ["Optional"] = "可选",
            ["Open Setup Window"] = "打开配置向导",
            ["Open EditorPrefs"] = "打开 EditorPrefs",
        };

        private static readonly Dictionary<string, string> ZhToEn = BuildReverseMap();

        private static Dictionary<string, string> BuildReverseMap()
        {
            var rev = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kvp in EnToZh)
            {
                if (!rev.ContainsKey(kvp.Value))
                {
                    rev[kvp.Value] = kvp.Key;
                }
            }
            return rev;
        }

        public static string T(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;

            if (IsChinese)
            {
                return EnToZh.TryGetValue(text, out var zh) ? zh : text;
            }
            else
            {
                return ZhToEn.TryGetValue(text, out var en) ? en : text;
            }
        }

        public static void ApplyToTree(VisualElement root)
        {
            if (root == null) return;
            ApplyElementRecursive(root);
        }

        private static void ApplyElementRecursive(VisualElement el)
        {
            if (el == null) return;

            // Skip elements whose text is dynamic data (version, paths, JSON, language toggle itself)
            string elName = el.name;
            if (elName != "language-toggle-button"
                && elName != "version-label"
                && elName != "title"
                && elName != "config-path"
                && elName != "config-json"
                && elName != "http-url"
                && elName != "project-server-name")
            {
                if (el is ToolbarToggle tt)
                {
                    ApplyText(tt, tt.text, v => tt.text = v);
                }
                else if (el is Button btn)
                {
                    ApplyText(btn, btn.text, v => btn.text = v);
                }
                else if (el is Foldout foldout)
                {
                    ApplyText(foldout, foldout.text, v => foldout.text = v);
                }
                else if (el is Label lbl)
                {
                    ApplyText(lbl, lbl.text, v => lbl.text = v);
                }
            }

            int childCount = el.childCount;
            for (int i = 0; i < childCount; i++)
            {
                ApplyElementRecursive(el[i]);
            }
        }

        private static void ApplyText(VisualElement el, string currentText, Action<string> setter)
        {
            if (string.IsNullOrEmpty(currentText))
                return;

            // Recover or capture the canonical English text for this element.
            string canonicalEn;
            if (EnToZh.ContainsKey(currentText))
            {
                canonicalEn = currentText;
                OriginalTextMap.Remove(el);
                OriginalTextMap.Add(el, canonicalEn);
            }
            else if (OriginalTextMap.TryGetValue(el, out var savedEn))
            {
                // If runtime code changed the label to a new untracked string, respect it.
                if (EnToZh.TryGetValue(savedEn, out var savedZh)
                    && (currentText == savedZh || currentText == savedEn))
                {
                    canonicalEn = savedEn;
                }
                else if (ZhToEn.TryGetValue(currentText, out var revEn))
                {
                    canonicalEn = revEn;
                    OriginalTextMap.Remove(el);
                    OriginalTextMap.Add(el, canonicalEn);
                }
                else
                {
                    return;
                }
            }
            else if (ZhToEn.TryGetValue(currentText, out var revEn2))
            {
                canonicalEn = revEn2;
                OriginalTextMap.Add(el, canonicalEn);
            }
            else
            {
                return;
            }

            string target = IsChinese ? EnToZh[canonicalEn] : canonicalEn;
            if (!string.Equals(currentText, target, StringComparison.Ordinal))
            {
                setter(target);
            }
        }
    }
}
