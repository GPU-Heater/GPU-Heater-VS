using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GPU_Heater_VS
{
    public static class ApiClient
    {
        private static readonly HttpClient Client = new HttpClient();

        public static string GetBaseUrl()
        {
            var options = HeaterPackage.Instance?.GetOptions();
            string baseUrl = options?.ApiBaseUrl ?? "http://127.0.0.1:2004";
            return baseUrl.Trim().TrimEnd('/');
        }

        public static async Task<JObject> PostAsync(string endpoint, object payload)
        {
            using (var content = new StringContent(
                JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json"))
            using (var response = await Client.PostAsync(GetBaseUrl() + endpoint, content))
            {
                string responseString = await response.Content.ReadAsStringAsync();
                if (string.IsNullOrWhiteSpace(responseString))
                    return new JObject { ["success"] = response.IsSuccessStatusCode };

                JObject result;
                try
                {
                    result = JObject.Parse(responseString);
                }
                catch
                {
                    result = new JObject { ["data"] = responseString };
                }

                if (!response.IsSuccessStatusCode && result["error"] == null)
                    result["error"] = "GPU-Heater API returned HTTP " + (int)response.StatusCode + ".";
                return result;
            }
        }
    }

    public class EditorActions
    {
        public static async void ExecuteAction(string actionType, DTE dte)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                if (dte?.ActiveDocument == null)
                {
                    MessageBox.Show("Open a file before running a GPU-Heater code action.", "GPU-Heater");
                    return;
                }

                var doc = dte.ActiveDocument;
                var selection = (TextSelection)doc.Selection;
                string selectedText = selection.Text;
                string fileContent = selection.Parent.StartPoint.CreateEditPoint().GetText(selection.Parent.EndPoint);

                if (string.IsNullOrWhiteSpace(selectedText) && actionType != "fixError")
                    selectedText = fileContent;

                string endpoint = actionType == "fixError"
                    ? "/api/coder/ide/fix-error"
                    : "/api/coder/ide/inline-action";
                string workspacePath = GetWorkspacePath(dte);
                object payload;

                if (actionType == "fixError")
                {
                    string errorText = Microsoft.VisualBasic.Interaction.InputBox("Enter Error Log:", "Debug", "");
                    if (string.IsNullOrWhiteSpace(errorText)) return;
                    payload = new
                    {
                        workspace_path = workspacePath,
                        error = errorText,
                        file_content = fileContent,
                        current_file = doc.FullName
                    };
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(selectedText))
                    {
                        MessageBox.Show("Select code before running this action.", "GPU-Heater");
                        return;
                    }
                    payload = new
                    {
                        workspace_path = workspacePath,
                        selected_code = selectedText,
                        action_type = actionType,
                        language = doc.Language
                    };
                }

                var response = await ApiClient.PostAsync(endpoint, payload);
                if (response["success"] != null && !(bool)response["success"])
                {
                    MessageBox.Show((string)response["error"] ?? "GPU-Heater request failed.", "GPU-Heater Error");
                    return;
                }

                string result = (string)(response["fix"] ?? response["result"] ?? "");
                if (actionType == "explain")
                {
                    string escapedResult = JsonConvert.SerializeObject(result);
                    string js = "window.postMessage({ type: 'addBotResponse', title: 'Explanation for Selected Code', content: " + escapedResult + " }, '*');";
                    var toolWindow = HeaterToolWindowControl.Instance;
                    if (toolWindow != null) await toolWindow.ExecuteWebScriptAsync(js);
                }
                else if (!string.IsNullOrWhiteSpace(result))
                {
                    MessageBox.Show(result, "Heater AI Result");
                }
                else
                {
                    MessageBox.Show("GPU-Heater completed the action.", "GPU-Heater");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("GPU-Heater request failed: " + ex.Message, "Error");
            }
        }

        internal static string GetWorkspacePath(DTE dte)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(dte?.Solution?.FullName))
                    return Path.GetDirectoryName(dte.Solution.FullName) ?? "";
            }
            catch { }
            return "";
        }
    }

    public class ProjectActions
    {
        public static async void InspectFolder(DTE dte)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                string folderPath = EditorActions.GetWorkspacePath(dte);
                if (string.IsNullOrEmpty(folderPath))
                {
                    MessageBox.Show("No solution folder found to inspect.", "Warning");
                    return;
                }

                var response = await ApiClient.PostAsync("/api/coder/inspect", new { path = folderPath });
                if (response["success"] != null && (bool)response["success"])
                {
                    string data = (string)response["data"] ?? "";
                    dte.ItemOperations.NewFile("General\\Text File", "FolderAnalysis.md", Constants.vsViewKindTextView);
                    var selection = (TextSelection)dte.ActiveDocument.Selection;
                    selection.Insert("# Folder Analysis (" + folderPath + ")\n\n" + data);
                }
                else
                {
                    MessageBox.Show("Error: " + ((string)response["error"] ?? "Inspection failed."), "Inspection Failed");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Folder inspection failed: " + ex.Message, "Error");
            }
        }

        public static async void TrainSnippet(DTE dte)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            try
            {
                if (dte?.ActiveDocument == null)
                {
                    MessageBox.Show("Open a file before training a snippet.", "GPU-Heater");
                    return;
                }

                var doc = dte.ActiveDocument;
                var selection = (TextSelection)doc.Selection;
                string content = selection.Text;
                if (string.IsNullOrWhiteSpace(content))
                    content = selection.Parent.StartPoint.CreateEditPoint().GetText(selection.Parent.EndPoint);

                if (string.IsNullOrWhiteSpace(content))
                {
                    MessageBox.Show("No code/text to train.", "Warning");
                    return;
                }

                var response = await ApiClient.PostAsync("/api/coder/ide/train-snippet", new
                {
                    content = content,
                    filename = doc.Name
                });

                if (response["success"] != null && (bool)response["success"])
                    MessageBox.Show("✅ " + ((string)response["message"] ?? "Snippet trained."), "Training Successful");
                else
                    MessageBox.Show("Training failed: " + ((string)response["error"] ?? "Unknown error."), "Error");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Snippet training failed: " + ex.Message, "Error");
            }
        }
    }

    public class AutoCompleteService
    {
        public async Task<string> FetchGhostTextAsync(string documentText, int cursorPosition)
        {
            var options = HeaterPackage.Instance?.GetOptions();
            if (options != null && !options.AutoCompleteEnabled) return null;
            if (string.IsNullOrEmpty(documentText)) return null;

            cursorPosition = Math.Max(0, Math.Min(cursorPosition, documentText.Length));
            int prefixStart = Math.Max(0, cursorPosition - 1000);
            int suffixLength = Math.Min(documentText.Length - cursorPosition, 1000);
            string prefix = documentText.Substring(prefixStart, cursorPosition - prefixStart);
            string suffix = documentText.Substring(cursorPosition, suffixLength);

            try
            {
                var response = await ApiClient.PostAsync("/api/coder/ide/fim-complete", new { prefix, suffix });
                if (response["success"] != null && (bool)response["success"])
                    return ((string)response["completion"])?.Trim();
            }
            catch { }
            return null;
        }
    }

    public partial class HeaterToolWindowControl : UserControl
    {
        private static readonly HttpClient ApiHttpClient = CreateApiHttpClient();
        private static readonly HashSet<string> ExcludedDirectoryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".vs", "node_modules", "dist", "build", "bin", "obj", ".venv", "venv",
            "__pycache__", ".next", "target", "vendor", "coverage", "packages"
        };
        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".c", ".cc", ".cpp", ".cs", ".css", ".go", ".h", ".hpp", ".html", ".java",
            ".js", ".jsx", ".json", ".md", ".mjs", ".php", ".py", ".rb", ".rs", ".scss",
            ".sh", ".sql", ".svelte", ".toml", ".ts", ".tsx", ".txt", ".vue", ".xml",
            ".yaml", ".yml", ".ini", ".config", ".csproj", ".sln", ".props", ".targets"
        };

        private readonly ConcurrentDictionary<string, CancellationTokenSource> activeStreams =
            new ConcurrentDictionary<string, CancellationTokenSource>();
        private readonly ConcurrentDictionary<string, Stream> activeStreamContents =
            new ConcurrentDictionary<string, Stream>();

        public static HeaterToolWindowControl Instance { get; private set; }

        private static HttpClient CreateApiHttpClient()
        {
            var client = new HttpClient();
            client.Timeout = Timeout.InfiniteTimeSpan;
            return client;
        }

        public HeaterToolWindowControl()
        {
            InitializeComponent();
            Instance = this;
            Unloaded += (sender, args) => CancelAllStreams();
            _ = InitializeWebViewAsync();
        }

        public async Task ExecuteWebScriptAsync(string script)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (webView?.CoreWebView2 != null)
                await webView.CoreWebView2.ExecuteScriptAsync(script);
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                string userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "GPU_Heater_VS", "WebView2Data");
                Directory.CreateDirectory(userDataFolder);

                var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await webView.EnsureCoreWebView2Async(environment);
                webView.CoreWebView2.Settings.IsWebMessageEnabled = true;
                webView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
                webView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
                webView.NavigateToString(BuildHtmlContent());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GPU-Heater WebView Init Error: " + ex);
                MessageBox.Show("GPU-Heater webview could not be initialized: " + ex.Message, "GPU-Heater");
            }
        }

        private async void CoreWebView2_NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess && webView?.CoreWebView2 != null)
            {
                try
                {
                    await Task.Delay(150);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    await webView.CoreWebView2.ExecuteScriptAsync(
                        "if (typeof loadChatOptions === 'function') { loadChatOptions(); }");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine("GPU-Heater NavigationCompleted script error: " + ex);
                }
            }
        }

        private string BuildHtmlContent()
        {
            string htmlContent = ReadResourceText("ui.html");
            if (string.IsNullOrWhiteSpace(htmlContent))
                return "<html><body style='color:white;background:#1e1e1e;'><h2>GPU-Heater UI resources are missing.</h2></body></html>";

            var options = HeaterPackage.Instance?.GetOptions();
            string apiBase = ApiClient.GetBaseUrl();
            string language = options?.Language ?? "en";
            bool autoCompleteEnabled = options?.AutoCompleteEnabled ?? false;

            string langJson = ReadResourceText("lang.json");
            if (string.IsNullOrWhiteSpace(langJson)) langJson = "{}";
            string markedJs = ReadResourceText("marked.min.js");
            string codiconCss = ReadResourceText("codicon.min.css");
            if (string.IsNullOrWhiteSpace(codiconCss)) codiconCss = ReadResourceText("codicon.css");

            byte[] fontBytes = ReadResourceBytes("codicon.ttf");
            if (fontBytes != null && fontBytes.Length > 0)
            {
                string fontBase64 = Convert.ToBase64String(fontBytes);
                string embeddedFontFace = @"
                    @font-face {
                        font-family: 'codicon';
                        src: url('data:font/truetype;charset=utf-8;base64," + fontBase64 + @"') format('truetype');
                        font-weight: normal;
                        font-style: normal;
                    }";
                codiconCss = Regex.Replace(codiconCss ?? "", @"@font-face\s*\{[^}]*\}", "");
                codiconCss = embeddedFontFace + Environment.NewLine + codiconCss;
            }

            string injectCode = @"
                (function () {
                    var vscodeApi = {
                        postMessage: function (message) {
                            if (window.chrome && window.chrome.webview) {
                                window.chrome.webview.postMessage(JSON.stringify(message));
                            }
                        }
                    };
                    window.vscode = vscodeApi;
                    window.acquireVsCodeApi = function () { return vscodeApi; };
                    if (window.chrome && window.chrome.webview) {
                        window.chrome.webview.addEventListener('message', function (event) {
                            var payload = typeof event.data === 'string' ? JSON.parse(event.data) : event.data;
                            window.postMessage(payload, '*');
                        });
                    }
                })();
                window.i18nData = " + langJson + @";
                var API_BASE = " + JsonConvert.SerializeObject(apiBase) + @";
                var EXTENSION_LANGUAGE = " + JsonConvert.SerializeObject(language) + @";
                var AUTO_COMPLETE_ENABLED = " + (autoCompleteEnabled ? "true" : "false") + @";";

            string injectedHead = "<script>" + injectCode + "</script>" +
                "<style>" + (codiconCss ?? "") + "</style>" +
                (string.IsNullOrEmpty(markedJs) ? "" : "<script>" + markedJs + "</script>");

            htmlContent = Regex.Replace(htmlContent,
                @"<link[^>]*href=[""'][^""']*codicon[^""']*[""'][^>]*>", "",
                RegexOptions.IgnoreCase);
            htmlContent = Regex.Replace(htmlContent,
                @"<script[^>]*src=[""'][^""']*marked[^""']*[""'][^>]*></script>", "",
                RegexOptions.IgnoreCase);

            int headIndex = htmlContent.IndexOf("<head>", StringComparison.OrdinalIgnoreCase);
            if (headIndex >= 0)
            {
                int insertionIndex = headIndex + "<head>".Length;
                return htmlContent.Insert(insertionIndex, injectedHead);
            }
            return injectedHead + htmlContent;
        }

        private async void CoreWebView2_WebMessageReceived(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string rawJson = e.TryGetWebMessageAsString();
                if (string.IsNullOrWhiteSpace(rawJson))
                    rawJson = e.WebMessageAsJson;

                JObject data = JObject.Parse(rawJson);
                string messageType = (string)data["type"] ?? "";

                if (messageType == "getChatContext")
                    await HandleGetChatContextAsync(data);
                else if (messageType == "toggleAutoComplete")
                    SaveAutoCompleteSetting((bool?)data["value"] ?? false);
                else if (messageType == "changeExtLang")
                    SaveLanguageSetting((string)data["lang"] ?? "en");
                else if (messageType == "apiRequest")
                    await HandleApiRequestAsync(data);
                else if (messageType == "apiStream")
                    await HandleApiStreamAsync(data);
                else if (messageType == "apiCancelStream")
                    CancelStream((string)data["streamId"] ?? "");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("GPU-Heater webview message error: " + ex);
            }
        }

        private void SaveAutoCompleteSetting(bool enabled)
        {
            var options = HeaterPackage.Instance?.GetOptions();
            if (options == null) return;
            options.AutoCompleteEnabled = enabled;
            options.SaveSettingsToStorage();
        }

        private void SaveLanguageSetting(string language)
        {
            var options = HeaterPackage.Instance?.GetOptions();
            if (options == null) return;
            options.Language = string.IsNullOrWhiteSpace(language) ? "en" : language;
            options.SaveSettingsToStorage();
        }

        private async Task HandleGetChatContextAsync(JObject message)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var dte = (DTE)Package.GetGlobalService(typeof(DTE));
            string scope = (string)message["scope"] ?? "auto";
            bool includeFile = scope == "auto" || scope == "file";
            bool includeWorkspace = scope == "auto" || scope == "workspace";
            string workspacePath = EditorActions.GetWorkspacePath(dte);
            string activeFile = includeFile ? (dte?.ActiveDocument?.FullName ?? "") : "";
            string activeFileContent = "";

            if (includeFile && dte?.ActiveDocument != null)
            {
                try
                {
                    var selection = (TextSelection)dte.ActiveDocument.Selection;
                    activeFileContent = selection.Parent.StartPoint.CreateEditPoint().GetText(selection.Parent.EndPoint);
                    if (activeFileContent.Length > 18000)
                        activeFileContent = activeFileContent.Substring(0, 18000);
                }
                catch { activeFileContent = ""; }
            }

            string workspaceContext = "";
            if (includeWorkspace && !string.IsNullOrWhiteSpace(workspacePath))
            {
                bool includeContents = scope == "workspace";
                workspaceContext = await Task.Run(() => CollectWorkspaceContext(workspacePath, includeContents));
            }

            await PostWebMessageAsync(new JObject
            {
                ["type"] = "chatContextResponse",
                ["workspacePath"] = workspacePath,
                ["activeFile"] = activeFile,
                ["activeFileName"] = includeFile && !string.IsNullOrEmpty(activeFile) ? Path.GetFileName(activeFile) : "",
                ["activeFileContent"] = activeFileContent,
                ["workspaceContext"] = workspaceContext
            });
        }

        private static string CollectWorkspaceContext(string root, bool includeContents)
        {
            var files = new List<string>();
            var pendingDirectories = new Stack<string>();
            pendingDirectories.Push(root);
            int maxFiles = includeContents ? 80 : 150;

            while (pendingDirectories.Count > 0 && files.Count < maxFiles)
            {
                string current = pendingDirectories.Pop();
                try
                {
                    foreach (string file in Directory.GetFiles(current))
                    {
                        files.Add(file);
                        if (files.Count >= maxFiles) break;
                    }
                    if (files.Count >= maxFiles) break;

                    foreach (string directory in Directory.GetDirectories(current))
                    {
                        string name = Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        if (!ExcludedDirectoryNames.Contains(name))
                            pendingDirectories.Push(directory);
                    }
                }
                catch { }
            }

            var sections = new List<string> { "Workspace file tree:" };
            foreach (string file in files)
                sections.Add(GetRelativePath(root, file));

            if (!includeContents) return string.Join("\n", sections);

            int remainingChars = 24000;
            foreach (string file in files)
            {
                if (remainingChars <= 0) break;
                if (!TextExtensions.Contains(Path.GetExtension(file))) continue;
                try
                {
                    var info = new FileInfo(file);
                    if (info.Length > 96 * 1024) continue;
                    string content = File.ReadAllText(file, Encoding.UTF8);
                    if (content.IndexOf('\0') >= 0 || string.IsNullOrWhiteSpace(content)) continue;
                    string snippet = content.Substring(0, Math.Min(Math.Min(3500, remainingChars), content.Length));
                    string relativePath = GetRelativePath(root, file);
                    sections.Add("\n--- " + relativePath + " ---\n" + snippet);
                    remainingChars -= snippet.Length;
                }
                catch { }
            }
            return string.Join("\n", sections);
        }

        private static string GetRelativePath(string root, string file)
        {
            try
            {
                string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                var rootUri = new Uri(normalizedRoot, UriKind.Absolute);
                var fileUri = new Uri(Path.GetFullPath(file), UriKind.Absolute);
                return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString())
                    .Replace('/', Path.DirectorySeparatorChar);
            }
            catch { return file; }
        }

        private async Task HandleApiRequestAsync(JObject message)
        {
            string requestId = (string)message["requestId"] ?? "";
            string path = (string)message["path"] ?? "";
            if (string.IsNullOrWhiteSpace(requestId)) return;
            if (!IsAllowedApiPath(path))
            {
                await PostWebMessageAsync(new JObject
                {
                    ["type"] = "apiResponse",
                    ["requestId"] = requestId,
                    ["ok"] = false,
                    ["error"] = "Only GPU-Heater API paths are allowed."
                });
                return;
            }

            try
            {
                string method = ((string)message["method"] ?? "GET").ToUpperInvariant();
                string fullUrl = ApiClient.GetBaseUrl() + path;

                using (var request = new HttpRequestMessage(new HttpMethod(method), fullUrl))
                {
                    request.Headers.Accept.ParseAdd("application/json");
                    JToken body = message["body"];
                    if (body != null && body.Type != JTokenType.Null && method != "GET" && method != "HEAD")
                        request.Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");

                    using (var response = await ApiHttpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead))
                    {
                        string raw = await response.Content.ReadAsStringAsync();
                        JToken parsed;
                        try { parsed = string.IsNullOrWhiteSpace(raw) ? JValue.CreateNull() : JToken.Parse(raw); }
                        catch { parsed = new JValue(raw); }

                        string error = null;
                        if (!response.IsSuccessStatusCode)
                        {
                            var parsedObject = parsed as JObject;
                            error = (string)(parsedObject?["error"] ?? parsedObject?["message"])
                                ?? "GPU-Heater API returned HTTP " + (int)response.StatusCode + ".";
                        }

                        await PostWebMessageAsync(new JObject
                        {
                            ["type"] = "apiResponse",
                            ["requestId"] = requestId,
                            ["ok"] = response.IsSuccessStatusCode,
                            ["status"] = (int)response.StatusCode,
                            ["data"] = parsed,
                            ["error"] = error == null ? JValue.CreateNull() : new JValue(error)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                await PostWebMessageAsync(new JObject
                {
                    ["type"] = "apiResponse",
                    ["requestId"] = requestId,
                    ["ok"] = false,
                    ["error"] = ex.Message
                });
            }
        }

        private async Task HandleApiStreamAsync(JObject message)
        {
            string streamId = (string)message["streamId"] ?? "";
            string path = (string)message["path"] ?? "";
            if (string.IsNullOrWhiteSpace(streamId)) return;
            if (!IsAllowedApiPath(path))
            {
                await PostStreamErrorAsync(streamId, "Only GPU-Heater API paths are allowed.", false);
                return;
            }

            var cancellation = new CancellationTokenSource();
            var previous = activeStreams.AddOrUpdate(streamId, cancellation, (key, existing) =>
            {
                existing.Cancel();
                existing.Dispose();
                return cancellation;
            });

            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, ApiClient.GetBaseUrl() + path))
                {
                    request.Headers.Accept.ParseAdd("text/event-stream");
                    JObject fields = message["fields"] as JObject ?? new JObject();
                    string contentType = (string)message["contentType"] ?? "form";
                    if (string.Equals(contentType, "json", StringComparison.OrdinalIgnoreCase))
                    {
                        request.Content = new StringContent(JsonConvert.SerializeObject(fields), Encoding.UTF8, "application/json");
                    }
                    else
                    {
                        var formValues = fields.Properties().Select(property => new KeyValuePair<string, string>(
                            property.Name,
                            property.Value.Type == JTokenType.Null ? "" : property.Value.ToString()));
                        request.Content = new FormUrlEncodedContent(formValues);
                    }

                    using (var response = await ApiHttpClient.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            string errorBody = await response.Content.ReadAsStringAsync();
                            string errorMessage = "GPU-Heater API returned HTTP " + (int)response.StatusCode + ".";
                            try
                            {
                                var errorJson = JObject.Parse(errorBody);
                                errorMessage = (string)(errorJson["message"] ?? errorJson["error"]) ?? errorMessage;
                            }
                            catch
                            {
                                if (!string.IsNullOrWhiteSpace(errorBody)) errorMessage = errorBody;
                            }
                            await PostStreamErrorAsync(streamId, errorMessage, false);
                            return;
                        }

                        using (var responseStream = await response.Content.ReadAsStreamAsync())
                        {
                            activeStreamContents[streamId] = responseStream;
                            cancellation.Token.ThrowIfCancellationRequested();
                            using (var reader = new StreamReader(responseStream, Encoding.UTF8))
                            {
                                char[] buffer = new char[8192];
                                int read;
                                while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
                                {
                                    cancellation.Token.ThrowIfCancellationRequested();
                                    await PostWebMessageAsync(new JObject
                                    {
                                        ["type"] = "apiStreamChunk",
                                        ["streamId"] = streamId,
                                        ["chunk"] = new string(buffer, 0, read)
                                    });
                                }
                            }
                        }
                    }
                }

                await PostWebMessageAsync(new JObject { ["type"] = "apiStreamDone", ["streamId"] = streamId });
            }
            catch (OperationCanceledException)
            {
                await PostStreamErrorAsync(streamId, "Generation cancelled.", true);
            }
            catch (Exception ex)
            {
                await PostStreamErrorAsync(streamId, ex.Message, cancellation.IsCancellationRequested);
            }
            finally
            {
                Stream activeContent;
                activeStreamContents.TryRemove(streamId, out activeContent);
                CancellationTokenSource removed;
                if (activeStreams.TryGetValue(streamId, out removed) && ReferenceEquals(removed, cancellation))
                    activeStreams.TryRemove(streamId, out removed);
                cancellation.Dispose();
            }
        }

        private static bool IsAllowedApiPath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path.StartsWith("/api/", StringComparison.Ordinal) &&
                !path.StartsWith("//", StringComparison.Ordinal) &&
                path.IndexOf('\r') < 0 && path.IndexOf('\n') < 0;
        }

        private async Task PostStreamErrorAsync(string streamId, string error, bool aborted)
        {
            await PostWebMessageAsync(new JObject
            {
                ["type"] = "apiStreamError",
                ["streamId"] = streamId,
                ["error"] = error,
                ["aborted"] = aborted
            });
        }

        private async Task PostWebMessageAsync(JToken message)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (webView?.CoreWebView2 != null)
                webView.CoreWebView2.PostWebMessageAsJson(JsonConvert.SerializeObject(message));
        }

        private void CancelStream(string streamId)
        {
            CancellationTokenSource cancellation;
            if (!string.IsNullOrEmpty(streamId) && activeStreams.TryGetValue(streamId, out cancellation))
            {
                try { cancellation.Cancel(); }
                catch (ObjectDisposedException) { }
                Stream activeContent;
                if (activeStreamContents.TryGetValue(streamId, out activeContent))
                {
                    try { activeContent.Dispose(); }
                    catch { }
                }
            }
        }

        private void CancelAllStreams()
        {
            foreach (var item in activeStreams)
            {
                try { item.Value.Cancel(); }
                catch (ObjectDisposedException) { }
                Stream activeContent;
                if (activeStreamContents.TryGetValue(item.Key, out activeContent))
                {
                    try { activeContent.Dispose(); }
                    catch { }
                }
            }
        }

        private string ReadResourceText(string fileName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            string resourceName = assembly.GetManifestResourceNames().FirstOrDefault(
                name => name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
            if (resourceName == null) return "";

            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private byte[] ReadResourceBytes(string fileName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            string resourceName = assembly.GetManifestResourceNames().FirstOrDefault(
                name => name.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase));
            if (resourceName == null) return null;

            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            using (var output = new MemoryStream())
            {
                stream.CopyTo(output);
                return output.ToArray();
            }
        }
    }
}