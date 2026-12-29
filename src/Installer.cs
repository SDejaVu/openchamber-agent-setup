// OpenChamber Agent Setup — установщик доработок агента OpenChamber для Windows 10/11.
// Компилируется встроенным csc.exe .NET Framework 4.8 (C# 5), без внешних зависимостей.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OpenChamberAgentSetup
{
    public class InstallOptions
    {
        public string Root;
        public string AppPath;
        public string LogPath;
        public string MockApiBase;
        public bool Silent;
        public bool SkipApi;
        public HashSet<string> Components = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ProviderKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string OpenAIAdminKey;
    }

    public class InstallResult
    {
        public List<string> Installed = new List<string>();
        public List<string> Warnings = new List<string>();
        public List<string> Errors = new List<string>();
        public bool BackupCreated;
        public string BackupDir;
    }

    public static class Json
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer
        {
            MaxJsonLength = int.MaxValue,
            RecursionLimit = 200
        };

        public static string Quote(string value)
        {
            return Serializer.Serialize(value);
        }

        public static Dictionary<string, object> ParseObject(string path)
        {
            string text = File.ReadAllText(path, new UTF8Encoding(false));
            return ParseText(text);
        }

        public static Dictionary<string, object> ParseText(string text)
        {
            Dictionary<string, object> obj = Serializer.DeserializeObject(text) as Dictionary<string, object>;
            if (obj == null) throw new InvalidOperationException("Некорректный JSON");
            return obj;
        }

        public static object Clone(object value)
        {
            if (value == null) return null;
            Dictionary<string, object> dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object> pair in dict) copy[pair.Key] = Clone(pair.Value);
                return copy;
            }
            string s = value as string;
            if (s != null) return s;
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                List<object> list = new List<object>();
                foreach (object item in enumerable) list.Add(Clone(item));
                return list.ToArray();
            }
            return value;
        }

        private static object ResolveMarkers(object value)
        {
            string s = value as string;
            if (s != null) return s == "__PRESERVE__" ? "" : s;
            Dictionary<string, object> dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                Dictionary<string, object> copy = new Dictionary<string, object>();
                foreach (KeyValuePair<string, object> pair in dict) copy[pair.Key] = ResolveMarkers(pair.Value);
                return copy;
            }
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                List<object> list = new List<object>();
                foreach (object item in enumerable) list.Add(ResolveMarkers(item));
                return list.ToArray();
            }
            return value;
        }

        public static void Merge(Dictionary<string, object> target, Dictionary<string, object> patch)
        {
            foreach (KeyValuePair<string, object> pair in patch)
            {
                string marker = pair.Value as string;
                if (marker == "__PRESERVE__")
                {
                    object existing;
                    bool keep = false;
                    if (target.TryGetValue(pair.Key, out existing) && existing != null)
                    {
                        string existingString = existing as string;
                        if (existingString == null || existingString.Length > 0) keep = true;
                    }
                    if (!keep) target[pair.Key] = "";
                    continue;
                }
                Dictionary<string, object> patchDict = pair.Value as Dictionary<string, object>;
                object targetValue;
                Dictionary<string, object> targetDict = null;
                if (target.TryGetValue(pair.Key, out targetValue)) targetDict = targetValue as Dictionary<string, object>;
                if (patchDict != null && targetDict != null)
                {
                    Merge(targetDict, patchDict);
                }
                else
                {
                    target[pair.Key] = ResolveMarkers(Clone(pair.Value));
                }
            }
        }

        public static void SaveObject(string path, Dictionary<string, object> obj)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, obj, 0);
            sb.Append("\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static void WriteIndent(StringBuilder sb, int indent)
        {
            sb.Append(' ', indent * 2);
        }

        private static void WriteValue(StringBuilder sb, object value, int indent)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            string s = value as string;
            if (s != null)
            {
                sb.Append(Serializer.Serialize(s));
                return;
            }
            if (value is bool)
            {
                sb.Append(((bool)value) ? "true" : "false");
                return;
            }
            IDictionary<string, object> dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append("{\n");
                bool first = true;
                foreach (KeyValuePair<string, object> pair in dict)
                {
                    if (!first) sb.Append(",\n");
                    first = false;
                    WriteIndent(sb, indent + 1);
                    sb.Append(Serializer.Serialize(pair.Key));
                    sb.Append(": ");
                    WriteValue(sb, pair.Value, indent + 1);
                }
                sb.Append("\n");
                WriteIndent(sb, indent);
                sb.Append("}");
                return;
            }
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null)
            {
                List<object> items = new List<object>();
                foreach (object item in enumerable) items.Add(item);
                if (items.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    WriteIndent(sb, indent + 1);
                    WriteValue(sb, items[i], indent + 1);
                }
                sb.Append("\n");
                WriteIndent(sb, indent);
                sb.Append("]");
                return;
            }
            if (value is bool)
            {
                sb.Append(((bool)value) ? "true" : "false");
                return;
            }
            IFormattable formattable = value as IFormattable;
            if (formattable != null)
            {
                sb.Append(formattable.ToString(null, CultureInfo.InvariantCulture));
                return;
            }
            sb.Append(Serializer.Serialize(value.ToString()));
        }
    }

    public class ProviderSpec
    {
        public string Id;
        public string Name;
        public string Label;
        public string BaseUrl;
        public string ModelsPath;
        public string Hint;

        public ProviderSpec(string id, string name, string label, string baseUrl, string modelsPath, string hint)
        {
            Id = id; Name = name; Label = label; BaseUrl = baseUrl; ModelsPath = modelsPath; Hint = hint;
        }
    }

    public class ProviderValidationResult
    {
        public bool Ok;
        public int Status;
        public string Message;
    }

    public static class ProviderApi
    {
        static ProviderApi()
        {
            // .NET Framework defaults to older protocols on some Windows setups; real provider APIs require TLS 1.2+.
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)(3072 | 12288); }
            catch
            {
                try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; } catch { }
            }
        }

        public static readonly ProviderSpec[] All = new ProviderSpec[]
        {
            new ProviderSpec("deepseek", "DeepSeek", "DeepSeek", "https://api.deepseek.com", "/models", "основной экономный провайдер · deepseek-flash"),
            new ProviderSpec("xai", "xAI", "xAI", "https://api.x.ai/v1", "/models", "резервный провайдер · grok-4.3"),
            new ProviderSpec("openai", "OpenAI", "OpenAI", "https://api.openai.com/v1", "/models", "самые дешёвые модели GPT · gpt-6-luna-flex")
        };

        public static ProviderSpec Find(string id)
        {
            foreach (ProviderSpec spec in All)
            {
                if (string.Equals(spec.Id, id, StringComparison.OrdinalIgnoreCase)) return spec;
            }
            return null;
        }

        private static ProviderValidationResult Fail(string message)
        {
            ProviderValidationResult r = new ProviderValidationResult();
            r.Ok = false;
            r.Message = message;
            return r;
        }

        private static string ShortDetail(string body)
        {
            if (string.IsNullOrEmpty(body)) return "";
            string text = Regex.Replace(body, "\\s+", " ").Trim();
            if (text.Length > 140) text = text.Substring(0, 140) + "…";
            return text;
        }

        public static ProviderValidationResult Validate(string id, string rawKey, string mockApiBase)
        {
            ProviderSpec spec = Find(id);
            if (spec == null) return Fail("неизвестный провайдер");
            string key = (rawKey ?? "").Trim();
            if (key.Length == 0) return Fail("пустой ключ");
            if (key.Any(char.IsWhiteSpace)) return Fail("ключ содержит пробелы или переносы строк");
            bool mock = !string.IsNullOrEmpty(mockApiBase);
            string url = mock
                ? mockApiBase.Trim().TrimEnd('/') + "/" + spec.Id + "/models"
                : spec.BaseUrl.TrimEnd('/') + spec.ModelsPath;
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 20000;
                request.ReadWriteTimeout = 20000;
                request.UserAgent = "OpenChamber-Agent-Setup/1.2";
                request.Accept = "application/json";
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
                request.AllowAutoRedirect = true;
                request.ServicePoint.Expect100Continue = false;
                if (mock) request.Proxy = null;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300)
                    {
                        ProviderValidationResult ok = new ProviderValidationResult();
                        ok.Ok = true;
                        ok.Status = code;
                        ok.Message = "HTTP " + code;
                        return ok;
                    }
                    return Fail("API вернул HTTP " + code);
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    int code = (int)response.StatusCode;
                    string detail = "";
                    try
                    {
                        using (Stream stream = response.GetResponseStream())
                        using (StreamReader reader = new StreamReader(stream))
                        {
                            detail = ShortDetail(reader.ReadToEnd());
                        }
                    }
                    catch { }
                    string message;
                    if (code == 401 || code == 403) message = "ключ отклонён провайдером (HTTP " + code + ")";
                    else if (code == 429) message = "превышен лимит запросов (HTTP 429)";
                    else message = "API вернул HTTP " + code + (detail.Length > 0 ? ": " + detail : "");
                    ProviderValidationResult fail = Fail(message);
                    fail.Status = code;
                    return fail;
                }
                if (ex.Status == WebExceptionStatus.Timeout) return Fail("превышено время ожидания ответа API");
                return Fail("нет связи с API: " + ex.Message);
            }
            catch (Exception ex)
            {
                return Fail("ошибка запроса: " + ex.Message);
            }
        }

        public static ProviderValidationResult ValidateOpenAIAdmin(string rawKey, string mockApiBase)
        {
            string key = (rawKey ?? "").Trim();
            if (key.Length == 0) return Fail("пустой ключ");
            if (key.Any(char.IsWhiteSpace)) return Fail("ключ содержит пробелы или переносы строк");
            bool mock = !string.IsNullOrEmpty(mockApiBase);
            string baseUrl = mock
                ? mockApiBase.Trim().TrimEnd('/') + "/openai/organization/costs"
                : "https://api.openai.com/v1/organization/costs";
            long endSec = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            long startSec = endSec - 30L * 86400L;
            string url = baseUrl + "?start_time=" + startSec + "&end_time=" + endSec + "&bucket_width=1d&limit=1";
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "GET";
                request.Timeout = 20000;
                request.ReadWriteTimeout = 20000;
                request.UserAgent = "OpenChamber-Agent-Setup/1.2";
                request.Accept = "application/json";
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
                request.AllowAutoRedirect = true;
                request.ServicePoint.Expect100Continue = false;
                if (mock) request.Proxy = null;
                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    if (code >= 200 && code < 300)
                    {
                        ProviderValidationResult ok = new ProviderValidationResult();
                        ok.Ok = true;
                        ok.Status = code;
                        ok.Message = "HTTP " + code;
                        return ok;
                    }
                    return Fail("API вернул HTTP " + code);
                }
            }
            catch (WebException ex)
            {
                HttpWebResponse response = ex.Response as HttpWebResponse;
                if (response != null)
                {
                    int code = (int)response.StatusCode;
                    string message;
                    if (code == 401) message = "Admin-ключ отклонён (HTTP 401)";
                    else if (code == 403) message = "Admin-ключу не хватает права api.usage.read (HTTP 403)";
                    else message = "API вернул HTTP " + code;
                    ProviderValidationResult fail = Fail(message);
                    fail.Status = code;
                    return fail;
                }
                if (ex.Status == WebExceptionStatus.Timeout) return Fail("превышено время ожидания ответа API");
                return Fail("нет связи с API: " + ex.Message);
            }
            catch (Exception ex)
            {
                return Fail("ошибка запроса: " + ex.Message);
            }
        }
    }

    public class StrataGpu
    {
        public string Name = "";
        public double VramGb;
        public string Backend = "";
    }

    public class StrataHardware
    {
        public string CpuName = "";
        public int Cores;
        public int Threads;
        public double RamGb;
        public List<StrataGpu> Gpus = new List<StrataGpu>();
        public double SystemDriveFreeGb;
        public double MaxFixedDriveFreeGb;
        public string SystemDrive = "C:";

        public double MaxVramGb()
        {
            double max = 0;
            foreach (StrataGpu g in Gpus)
            {
                if (g.VramGb > max) max = g.VramGb;
            }
            return max;
        }

        public bool HasStrataGpu()
        {
            foreach (StrataGpu g in Gpus)
            {
                if (g.Backend.StartsWith("NVIDIA", StringComparison.OrdinalIgnoreCase)
                    || g.Backend.StartsWith("AMD", StringComparison.OrdinalIgnoreCase)
                    || g.Backend.StartsWith("Intel Arc", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public string GpuSummary()
        {
            if (Gpus.Count == 0) return "не найдена";
            List<string> parts = new List<string>();
            Dictionary<string, int> counts = new Dictionary<string, int>();
            foreach (StrataGpu g in Gpus)
            {
                string key = g.Name + " (" + VramGbText(g.VramGb) + ", " + g.Backend + ")";
                int n;
                counts.TryGetValue(key, out n);
                counts[key] = n + 1;
            }
            foreach (KeyValuePair<string, int> pair in counts)
            {
                parts.Add(pair.Value > 1 ? pair.Key + " ×" + pair.Value : pair.Key);
            }
            return string.Join("; ", parts.ToArray());
        }

        public string VramGbText(double vram)
        {
            if (vram >= 1) return vram.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ";
            return (vram * 1024).ToString("0", CultureInfo.InvariantCulture) + " МБ";
        }

        public string Summary()
        {
            string cpu = string.IsNullOrEmpty(CpuName) ? "неизвестно" : CpuName.Trim();
            string cpuText = cpu + (Cores > 0 ? " (" + Cores + " ядер / " + Threads + " потоков)" : "");
            return "CPU: " + cpuText
                + "; ОЗУ: " + RamGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ"
                + "; GPU: " + GpuSummary()
                + "; свободно на " + SystemDrive + " " + SystemDriveFreeGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ"
                + " (максимум на фиксированных дисках: " + MaxFixedDriveFreeGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ)";
        }
    }

    public class StrataRecommendation
    {
        public string Source = "pc-analysis";
        public string ModelId = "";
        public string Title = "";
        public string Family = "";
        public string Model = "";
        public int Context = 131072;
        public string ContextLabel = "128k";
        public string Vision = "cpu";
        public string LaunchCommand = "";
        public string DownloadText = "";
        public string WarningText = "";
        public string Url = "";
        public bool Running;
        public Dictionary<string, object> ProviderConfig;
    }

    public class StrataAssessment
    {
        public StrataHardware Hardware;
        public bool HasGpu;
        public string CliPath = "";
        public StrataRecommendation Running;
        public StrataRecommendation Planned;
        public StrataRecommendation Chosen;
    }

    public static class StrataPlanner
    {
        private static Dictionary<string, object> Dict(params object[] pairs)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) d[Convert.ToString(pairs[i])] = pairs[i + 1];
            return d;
        }

        private static object GetValue(Dictionary<string, object> obj, string key)
        {
            object v;
            if (obj != null && obj.TryGetValue(key, out v)) return v;
            return null;
        }

        private static string GetString(Dictionary<string, object> obj, string key)
        {
            object v = GetValue(obj, key);
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static int GetInt(Dictionary<string, object> obj, string key, int fallback)
        {
            object v = GetValue(obj, key);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return fallback; }
        }

        public static string DetectCli(string root)
        {
            List<string> candidates = new List<string>();
            if (!string.IsNullOrEmpty(root))
            {
                candidates.Add(Path.Combine(root, "AppData", "Local", "Strata", "terminal", "current", "bin", "strata.cmd"));
            }
            string actualProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool realProfile = !string.IsNullOrEmpty(root) && string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.GetFullPath(actualProfile).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            if (realProfile || string.IsNullOrEmpty(root))
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(local)) candidates.Add(Path.Combine(local, "Strata", "terminal", "current", "bin", "strata.cmd"));
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string raw in pathEnv.Split(';'))
                {
                    string dir = raw.Trim().Trim('"');
                    if (dir.Length == 0) continue;
                    try
                    {
                        candidates.Add(Path.Combine(dir, "strata.cmd"));
                        candidates.Add(Path.Combine(dir, "strata.exe"));
                        candidates.Add(Path.Combine(dir, "strata.bat"));
                    }
                    catch { }
                }
            }
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch { }
            }
            return "";
        }

        public static string RunCli(string cliPath, string arguments, int timeoutMs)
        {
            ProcessStartInfo psi = new ProcessStartInfo();
            string quotedCli = "\"" + cliPath + "\"";
            if (cliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || cliPath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            {
                psi.FileName = "cmd.exe";
                psi.Arguments = "/d /s /c \"\"" + cliPath + "\" " + arguments + "\"";
            }
            else
            {
                psi.FileName = cliPath;
                psi.Arguments = arguments;
            }
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;
            try { psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8"; psi.EnvironmentVariables["PYTHONUTF8"] = "1"; } catch { }
            using (Process p = new Process())
            {
                p.StartInfo = psi;
                p.Start();
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("strata " + arguments + " не ответил за " + (timeoutMs / 1000) + " с");
                }
                return (stdout + "\n" + stderr).Trim();
            }
        }

        private static Dictionary<string, object> ParseCliJson(string output)
        {
            if (string.IsNullOrEmpty(output)) return null;
            string trimmed = output.Trim();
            int start = trimmed.IndexOf('{');
            if (start < 0) return null;
            int end = trimmed.LastIndexOf('}');
            if (end <= start) return null;
            string candidate = trimmed.Substring(start, end - start + 1);
            // Some commands append human lines after the JSON; JSON itself may be multi-line.
            try { return Json.ParseText(candidate); } catch { }
            foreach (string line in trimmed.Split('\n'))
            {
                string l = line.Trim();
                if (!l.StartsWith("{")) continue;
                try { return Json.ParseText(l); } catch { }
            }
            return null;
        }

        public static StrataHardware CollectHardware(string root)
        {
            StrataHardware hw = new StrataHardware();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        hw.CpuName = Convert.ToString(mo["Name"] ?? "");
                        try { hw.Cores = Convert.ToInt32(mo["NumberOfCores"]); } catch { }
                        try { hw.Threads = Convert.ToInt32(mo["NumberOfLogicalProcessors"]); } catch { }
                        break;
                    }
                }
            }
            catch { }
            if (string.IsNullOrEmpty(hw.CpuName))
            {
                try
                {
                    object cpu = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null);
                    if (cpu != null) hw.CpuName = Convert.ToString(cpu).Trim();
                }
                catch { }
            }
            if (hw.Threads <= 0) hw.Threads = Environment.ProcessorCount;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        hw.RamGb = Math.Round(Convert.ToDouble(mo["TotalPhysicalMemory"], CultureInfo.InvariantCulture) / 1073741824.0, 1);
                        break;
                    }
                }
            }
            catch { }

            List<string> wmiNames = new List<string>();
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, AdapterRAM FROM Win32_VideoController"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string name = Convert.ToString(mo["Name"] ?? "").Trim();
                        if (name.Length == 0) continue;
                        if (Regex.IsMatch(name, "(?i)Microsoft Basic|Remote Display|Remote Desktop|Virtual|VMware|VirtualBox|Hyper-V|Citrix|Parsec|Indirect Display|Mirror Driver|DameWare")) continue;
                        wmiNames.Add(name);
                        StrataGpu g = new StrataGpu();
                        g.Name = name;
                        try { g.VramGb = Math.Round(Convert.ToDouble(mo["AdapterRAM"], CultureInfo.InvariantCulture) / 1073741824.0, 2); } catch { }
                        g.Backend = BackendForGpu(name);
                        hw.Gpus.Add(g);
                    }
                }
            }
            catch { }

            // nvidia-smi gives the real VRAM size (WMI AdapterRAM is capped at 4 GB).
            bool nvidiaSmiUsed = false;
            try
            {
                List<KeyValuePair<string, double>> smi = new List<KeyValuePair<string, double>>();
                ProcessStartInfo psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=name,memory.total --format=csv,noheader,nounits");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string outText = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (p.WaitForExit(8000))
                    {
                        foreach (string raw in outText.Split('\n'))
                        {
                            string line = raw.Trim();
                            if (line.Length == 0) continue;
                            int comma = line.LastIndexOf(',');
                            if (comma <= 0) continue;
                            string gname = line.Substring(0, comma).Trim();
                            double mib;
                            if (double.TryParse(line.Substring(comma + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mib))
                            {
                                smi.Add(new KeyValuePair<string, double>(gname, Math.Round(mib / 1024.0, 1)));
                            }
                        }
                    }
                }
                if (smi.Count > 0)
                {
                    List<StrataGpu> nvidiaWmi = new List<StrataGpu>();
                    foreach (StrataGpu g in hw.Gpus) if (g.Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0) nvidiaWmi.Add(g);
                    if (nvidiaWmi.Count == smi.Count)
                    {
                        for (int i = 0; i < smi.Count; i++)
                        {
                            nvidiaWmi[i].VramGb = smi[i].Value;
                        }
                        nvidiaSmiUsed = true;
                    }
                    else if (nvidiaWmi.Count == 0)
                    {
                        foreach (KeyValuePair<string, double> pair in smi)
                        {
                            StrataGpu g = new StrataGpu();
                            g.Name = pair.Key;
                            g.VramGb = pair.Value;
                            g.Backend = BackendForGpu(pair.Key);
                            hw.Gpus.Add(g);
                        }
                        nvidiaSmiUsed = true;
                    }
                }
            }
            catch { }

            if (!nvidiaSmiUsed)
            {
                // Registry fallback for real VRAM.
                try
                {
                    using (RegistryKey baseKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                    {
                        if (baseKey != null)
                        {
                            foreach (string subName in baseKey.GetSubKeyNames())
                            {
                                if (!Regex.IsMatch(subName, "^[0-9]{4}$")) continue;
                                try
                                {
                                    using (RegistryKey sub = baseKey.OpenSubKey(subName))
                                    {
                                        if (sub == null) continue;
                                        string desc = Convert.ToString(sub.GetValue("DriverDesc") ?? "");
                                        long bytes = 0;
                                        object qw = sub.GetValue("HardwareInformation.qwMemorySize");
                                        if (qw is long) bytes = (long)qw;
                                        else if (qw is int) bytes = (uint)(int)qw;
                                        else if (qw is byte[])
                                        {
                                            byte[] b = (byte[])qw;
                                            if (b.Length >= 8) bytes = BitConverter.ToInt64(b, 0);
                                        }
                                        if (bytes <= 0)
                                        {
                                            object ms = sub.GetValue("HardwareInformation.MemorySize");
                                            if (ms is byte[])
                                            {
                                                byte[] b = (byte[])ms;
                                                if (b.Length >= 4)
                                                {
                                                    uint v = BitConverter.ToUInt32(b, 0);
                                                    bytes = v;
                                                }
                                            }
                                            else if (ms is int) bytes = (uint)(int)ms;
                                        }
                                        if (bytes <= 0 || desc.Length == 0) continue;
                                        double gb = Math.Round(bytes / 1073741824.0, 1);
                                        foreach (StrataGpu g in hw.Gpus)
                                        {
                                            if (g.Name.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 && desc.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 && g.VramGb <= 4.5)
                                            {
                                                g.VramGb = gb;
                                                break;
                                            }
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
                catch { }
            }

            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    double freeGb = Math.Round(d.AvailableFreeSpace / 1073741824.0, 1);
                    if (freeGb > hw.MaxFixedDriveFreeGb) hw.MaxFixedDriveFreeGb = freeGb;
                }
                string sysRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                if (string.IsNullOrEmpty(sysRoot)) sysRoot = Path.GetPathRoot(Environment.SystemDirectory);
                if (!string.IsNullOrEmpty(sysRoot))
                {
                    hw.SystemDrive = sysRoot.TrimEnd('\\');
                    DriveInfo sd = new DriveInfo(sysRoot);
                    if (sd.IsReady) hw.SystemDriveFreeGb = Math.Round(sd.AvailableFreeSpace / 1073741824.0, 1);
                }
            }
            catch { }
            if (hw.MaxFixedDriveFreeGb <= 0) hw.MaxFixedDriveFreeGb = hw.SystemDriveFreeGb;
            // Тестовый хук: имитация ПК без видеокарты.
            string simulateNoGpu = Environment.GetEnvironmentVariable("OPENCHAMBER_NO_GPU");
            if (simulateNoGpu == "1" || string.Equals(simulateNoGpu, "true", StringComparison.OrdinalIgnoreCase)) hw.Gpus.Clear();
            return hw;
        }

        private static string BackendForGpu(string name)
        {
            if (Regex.IsMatch(name, "(?i)NVIDIA|GeForce|RTX|GTX|Quadro|Tesla")) return "NVIDIA CUDA";
            if (Regex.IsMatch(name, "(?i)AMD|Radeon|Ryzen AI Max|Strix Halo")) return "AMD HIP";
            if (Regex.IsMatch(name, "(?i)Intel.*Arc")) return "Intel Arc (SYCL, Linux)";
            return "не поддерживается Strata";
        }

        public static Dictionary<string, object> BuildProviderConfig(string modelId, string title, int context, string vision)
        {
            int input = Math.Max(4096, context - 4096);
            Dictionary<string, object> caps = new Dictionary<string, object>();
            caps["tools"] = true;
            caps["input"] = vision == "off" ? new string[] { "text" } : new string[] { "text", "image" };
            caps["output"] = new string[] { "text" };
            caps["reasoning"] = Dict("supported", true, "effort", new string[] { "low", "medium", "high" }, "toggle", true);
            List<object> variants = new List<object>();
            variants.Add(Dict("id", "low", "settings", Dict("reasoningEffort", "low"), "body", Dict("reasoning_budget_tokens", 2048)));
            variants.Add(Dict("id", "none", "body", Dict("reasoning_effort", "none")));
            variants.Add(Dict("id", "budget", "body", Dict("reasoning_budget_tokens", 4096)));
            Dictionary<string, object> model = new Dictionary<string, object>();
            model["name"] = title + " (Strata, local)";
            model["type"] = "chat";
            model["capabilities"] = caps;
            model["compatibility"] = Dict("reasoningField", "reasoning_content");
            model["variants"] = variants;
            model["limit"] = Dict("context", context, "input", input, "output", 16384);
            Dictionary<string, object> models = new Dictionary<string, object>();
            models[modelId] = model;
            Dictionary<string, object> provider = new Dictionary<string, object>();
            provider["package"] = "@opencode/ai/providers/openai-compatible";
            provider["name"] = "Strata (local)";
            provider["settings"] = Dict("baseURL", "http://127.0.0.1:8080/v1", "apiKey", "strata-local");
            provider["models"] = models;
            return provider;
        }

        private static string ContextLabel(int tokens)
        {
            if (tokens >= 131072 && tokens < 262144) return "128k";
            if (tokens >= 262144 && tokens < 524288) return "256k";
            if (tokens >= 524288) return "512k";
            if (tokens >= 65536) return "64k";
            if (tokens >= 32768) return "32k";
            return tokens.ToString(CultureInfo.InvariantCulture);
        }

        public static string ModelIdFor(string family, string model)
        {
            string fam = (family ?? "").Trim().ToLowerInvariant();
            string m = (model ?? "").Trim().ToLowerInvariant();
            string name;
            if (fam == "qwen") name = "qwen3.8-flash-next";
            else if (fam == "coder") name = "qwen3.8-flash-next-coder";
            else if (fam == "unsloth") name = "qwen3.8-flash-next-unsloth";
            else if (fam == "gyro") name = "qwen3.8-flash-next-gyro";
            else if (fam == "swift") name = "swift-1.5";
            else if (fam == "nvfp4") name = "qwen3.8-flash-next-nvfp4";
            else if (fam == "qwen36") name = "qwen3.6-35b-a3b";
            else if (fam == "ornith") name = "ornith-1.5-35b-a3b";
            else name = fam;
            return name + "-" + m;
        }

        public static StrataRecommendation RecommendFromHardware(StrataHardware hw)
        {
            if (!hw.HasStrataGpu()) return null;
            StrataRecommendation r = new StrataRecommendation();
            r.Source = "pc-analysis";
            double vram = hw.MaxVramGb();
            double effective = hw.RamGb + vram - 5.0;
            string family, model, title;
            int context = 131072;
            string note = "";
            if (effective >= 60.0)
            {
                family = "qwen"; model = "iq3_s"; title = "Qwen3.8-Flash-Next IQ3_S";
            }
            else if (effective >= 52.0)
            {
                family = "qwen"; model = "iq3_xxs"; title = "Qwen3.8-Flash-Next IQ3_XXS";
            }
            else if (effective >= 42.0)
            {
                family = "qwen"; model = "iq2_xs"; title = "Qwen3.8-Flash-Next IQ2_XS";
            }
            else if (effective >= 38.0)
            {
                family = "qwen"; model = "q2_0"; title = "Qwen3.8-Flash-Next Q2_0";
            }
            else if (vram >= 22.0)
            {
                family = "inkling-2-mini"; model = "sq-20"; title = "Inkling-2-Mini SQ-20";
            }
            else if (vram >= 15.0)
            {
                family = "inkling-2-mini"; model = "sq-15"; title = "Inkling-2-Mini SQ-15";
            }
            else if (vram >= 10.0)
            {
                family = "inkling-2-mini"; model = "sq-10"; title = "Inkling-2-Mini SQ-10";
            }
            else if (vram >= 4.0)
            {
                family = "inkling-2-mini"; model = "sq-10"; title = "Inkling-2-Mini SQ-10";
                note = "Видеокарта меньше 12 ГБ: часть модели пойдёт через ОЗУ/SSD, скорость будет ниже.";
            }
            else if (hw.RamGb >= 32.0)
            {
                family = "qwen36"; model = "ud-q4_k_xl"; title = "Qwen3.6-35B-A3B UD-Q4_K_XL"; context = 65536;
                note = "Поддерживаемая видеокарта не найдена: Strata сможет работать медленно через CPU/ОЗУ.";
            }
            else
            {
                family = "inkling-2-mini"; model = "sq-10"; title = "Inkling-2-Mini SQ-10";
                note = "Поддерживаемая видеокарта (NVIDIA RTX/GTX 10+, AMD RDNA, Intel Arc) не найдена; возможен запуск только с выгрузкой в ОЗУ/SSD.";
            }
            r.Family = family;
            r.Model = model;
            r.Title = title;
            r.ModelId = ModelIdFor(family, model);
            r.Context = context;
            r.ContextLabel = ContextLabel(context);
            r.Vision = "cpu";
            r.LaunchCommand = "strata launch --family " + family + " --model " + model + " --context " + r.ContextLabel + " --vision cpu --tune skip --access local --port 8080 --yes --no-tui";
            double est = 0;
            if (family == "qwen" && model == "iq3_s") est = 89.7;
            else if (family == "qwen" && model == "iq3_xxs") est = 75.0;
            else if (family == "qwen" && model == "iq2_xs") est = 65.0;
            else if (family == "qwen" && model == "q2_0") est = 62.0;
            else if (family == "inkling-2-mini" && model == "sq-20") est = 22.5;
            else if (family == "inkling-2-mini" && model == "sq-15") est = 17.5;
            else if (family == "inkling-2-mini" && model == "sq-10") est = 13.5;
            else if (family == "qwen36") est = 30.0;
            if (est > 0 && hw.MaxFixedDriveFreeGb > 0 && est > hw.MaxFixedDriveFreeGb)
            {
                note = (note.Length > 0 ? note + " " : "") + "Свободного места на диске (" + hw.MaxFixedDriveFreeGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ) может не хватить: нужно около " + est.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ.";
            }
            r.DownloadText = est > 0 ? "Ориентировочно около " + est.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ загрузки (модель, черновик и vision по умолчанию)." : "";
            r.WarningText = note;
            r.ProviderConfig = BuildProviderConfig(r.ModelId, r.Title, r.Context, r.Vision);
            return r;
        }

        public static StrataRecommendation ParsePlanRecommendation(string output)
        {
            Dictionary<string, object> root = ParseCliJson(output);
            if (root == null) return null;
            if (!(GetValue(root, "ok") is bool) || !(bool)GetValue(root, "ok")) return null;
            Dictionary<string, object> plan = GetValue(root, "plan") as Dictionary<string, object>;
            if (plan == null) return null;
            Dictionary<string, object> settings = GetValue(plan, "settings") as Dictionary<string, object>;
            Dictionary<string, object> model = GetValue(plan, "model") as Dictionary<string, object>;
            Dictionary<string, object> download = GetValue(plan, "download") as Dictionary<string, object>;
            if (settings == null || model == null) return null;
            string family = GetString(settings, "family");
            string modelName = GetString(settings, "model");
            if (string.IsNullOrEmpty(family) || string.IsNullOrEmpty(modelName)) return null;
            StrataRecommendation r = new StrataRecommendation();
            r.Source = "strata-plan";
            r.Family = family;
            r.Model = modelName;
            r.Title = GetString(model, "title");
            r.ModelId = ModelIdFor(family, modelName);
            r.Context = GetInt(settings, "context", 131072);
            r.ContextLabel = ContextLabel(r.Context);
            r.Vision = GetString(settings, "vision");
            if (string.IsNullOrEmpty(r.Vision)) r.Vision = "cpu";
            string flags = GetString(plan, "flags");
            if (flags.Length == 0) flags = "strata launch --family " + family + " --model " + modelName + " --context " + r.ContextLabel;
            if (flags.IndexOf("--yes", StringComparison.OrdinalIgnoreCase) < 0) flags += " --yes";
            if (flags.IndexOf("--no-tui", StringComparison.OrdinalIgnoreCase) < 0) flags += " --no-tui";
            r.LaunchCommand = flags;
            r.DownloadText = GetString(download, "text");
            object warnsObj = GetValue(plan, "warnings");
            IEnumerable warns = warnsObj as IEnumerable;
            if (warns != null && !(warnsObj is string))
            {
                List<string> lines = new List<string>();
                foreach (object w in warns) if (w != null) lines.Add(Convert.ToString(w));
                r.WarningText = string.Join(" ", lines.ToArray());
            }
            r.ProviderConfig = BuildProviderConfig(r.ModelId, r.Title, r.Context, r.Vision);
            return r;
        }

        public static StrataRecommendation GetPlanRecommendation(string cliPath)
        {
            if (string.IsNullOrEmpty(cliPath)) return null;
            try
            {
                string output = RunCli(cliPath, "launch --plan --output json", 30000);
                return ParsePlanRecommendation(output);
            }
            catch { return null; }
        }

        public static StrataRecommendation GetRunningRecommendation(string cliPath)
        {
            if (string.IsNullOrEmpty(cliPath)) return null;
            try
            {
                string statusOut = RunCli(cliPath, "launch --status --output json", 10000);
                Dictionary<string, object> status = ParseCliJson(statusOut);
                if (status == null) return null;
                object runningObj = GetValue(status, "running");
                IEnumerable running = runningObj as IEnumerable;
                if (running == null || runningObj is string) return null;
                string url = "";
                string state = "";
                foreach (object item in running)
                {
                    Dictionary<string, object> row = item as Dictionary<string, object>;
                    if (row == null) continue;
                    string st = GetString(row, "state");
                    string u = GetString(row, "url");
                    if (u.Length > 0 && (st == "ready" || st == "loading" || st == "starting"))
                    {
                        url = u.TrimEnd('/');
                        state = st;
                        if (st == "ready") break;
                    }
                }
                if (url.Length == 0) return null;
                string connectOut = RunCli(cliPath, "connect opencode --url " + url.Replace("/v1", "") + "/v1 --output json", 15000);
                Dictionary<string, object> conn = ParseCliJson(connectOut);
                if (conn == null) return null;
                object filesObj = GetValue(conn, "files");
                IEnumerable files = filesObj as IEnumerable;
                if (files == null) return null;
                foreach (object fileObj in files)
                {
                    Dictionary<string, object> file = fileObj as Dictionary<string, object>;
                    if (file == null) continue;
                    string text = GetString(file, "text");
                    if (text.Length == 0) continue;
                    Dictionary<string, object> parsed = Json.ParseText(text);
                    Dictionary<string, object> providers = GetValue(parsed, "providers") as Dictionary<string, object>;
                    Dictionary<string, object> strata = providers == null ? null : GetValue(providers, "strata") as Dictionary<string, object>;
                    if (strata == null) continue;
                    StrataRecommendation r = new StrataRecommendation();
                    r.Source = "strata-running";
                    r.Running = true;
                    r.ProviderConfig = (Dictionary<string, object>)Json.Clone(strata);
                    Dictionary<string, object> models = GetValue(strata, "models") as Dictionary<string, object>;
                    if (models != null)
                    {
                        foreach (KeyValuePair<string, object> pair in models)
                        {
                            r.ModelId = pair.Key;
                            Dictionary<string, object> m = pair.Value as Dictionary<string, object>;
                            if (m != null)
                            {
                                r.Title = GetString(m, "name");
                                Dictionary<string, object> limit = GetValue(m, "limit") as Dictionary<string, object>;
                                if (limit != null) r.Context = GetInt(limit, "context", r.Context);
                            }
                            break;
                        }
                    }
                    Dictionary<string, object> settings = GetValue(strata, "settings") as Dictionary<string, object>;
                    if (settings != null) r.Url = GetString(settings, "baseURL");
                    if (r.Title.EndsWith(" (Strata, local)", StringComparison.OrdinalIgnoreCase)) r.Title = r.Title.Substring(0, r.Title.Length - " (Strata, local)".Length);
                    if (string.IsNullOrEmpty(r.Title)) r.Title = r.ModelId;
                    r.ContextLabel = ContextLabel(r.Context);
                    r.WarningText = state == "ready" ? "" : "Сервер Strata запущен, но модель ещё загружается (" + state + ").";
                    return r;
                }
            }
            catch { }
            return null;
        }

        public static bool HasStrataGpu(string root)
        {
            try { return CollectHardware(root).HasStrataGpu(); } catch { return false; }
        }

        public static StrataAssessment Assess(string root)
        {
            StrataAssessment a = new StrataAssessment();
            try { a.Hardware = CollectHardware(root); } catch { a.Hardware = new StrataHardware(); }
            a.HasGpu = a.Hardware.HasStrataGpu();
            a.CliPath = DetectCli(root);
            if (!a.HasGpu)
            {
                // Strata работает только на поддерживаемой видеокарте: без неё интеграция не настраивается.
                return a;
            }
            if (a.CliPath.Length > 0)
            {
                try { a.Running = GetRunningRecommendation(a.CliPath); } catch { }
                try { a.Planned = GetPlanRecommendation(a.CliPath); } catch { }
            }
            if (a.Planned == null) a.Planned = RecommendFromHardware(a.Hardware);
            a.Chosen = a.Running ?? a.Planned;
            return a;
        }
    }


    public class InstallerEngine
    {
        public static bool IsOpenChamberRunning()
        {
            string[] names = new string[] { "OpenChamber", "OpenChamber Server", "OpenChamber Extension" };
            foreach (string name in names)
            {
                try
                {
                    Process[] processes = Process.GetProcessesByName(name);
                    if (processes.Length > 0) return true;
                }
                catch { }
            }
            return false;
        }

        public static readonly string[] ComponentOrder = { "config", "skills", "themes", "extensions", "cua", "ru", "strata" };

        private readonly InstallOptions options;
        private readonly Action<int, string> progress;
        private readonly InstallResult result = new InstallResult();
        private readonly HashSet<string> backedUpFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string root;
        private string payloadDir;
        private string backupDir;
        private string opencodeDir;
        private string openchamberDir;
        private string claudeDir;

        public InstallerEngine(InstallOptions opts, Action<int, string> progressCallback)
        {
            options = opts;
            progress = progressCallback;
        }

        public static string Label(string key)
        {
            switch (key)
            {
                case "config": return "Конфигурация агента";
                case "skills": return "Навыки и Claude-режим";
                case "themes": return "Темы Claude Dark / Light";
                case "extensions": return "Расширения OpenChamber";
                case "cua": return "CUA Driver";
                case "ru": return "Русская локализация";
                case "strata": return "Локальные модели Strata";
                default: return key;
            }
        }

        public static string DetectAppBase(string root)
        {
            foreach (string candidate in CandidateAppBases(root))
            {
                if (string.IsNullOrEmpty(candidate) || !Directory.Exists(candidate)) continue;
                if (FindAssets(candidate, root) != null) return candidate;
            }
            return "";
        }

        private static IEnumerable<string> CandidateAppBases(string root)
        {
            List<string> bases = new List<string>();
            string[] locals = new string[]
            {
                Path.Combine(root, "AppData", "Local"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            };
            foreach (string local in locals)
            {
                if (string.IsNullOrEmpty(local)) continue;
                string p1 = Path.Combine(local, "Programs", "@openchamberelectron");
                string p2 = Path.Combine(local, "Programs", "OpenChamber");
                if (!bases.Contains(p1, StringComparer.OrdinalIgnoreCase)) bases.Add(p1);
                if (!bases.Contains(p2, StringComparer.OrdinalIgnoreCase)) bases.Add(p2);
            }
            bases.Add(@"C:\Program Files\OpenChamber");
            bases.Add(@"C:\Program Files (x86)\OpenChamber");
            return bases;
        }

        public static string FindAssets(string appPath, string root)
        {
            List<string> bases = new List<string>();
            if (!string.IsNullOrEmpty(appPath)) bases.Add(appPath.Trim().Trim('"'));
            foreach (string candidate in CandidateAppBases(root))
            {
                if (!bases.Contains(candidate, StringComparer.OrdinalIgnoreCase)) bases.Add(candidate);
            }
            string[] rels = new string[]
            {
                @"resources\web-dist\assets",
                @"web-dist\assets",
                @"assets",
                @"resources\assets",
                ""
            };
            foreach (string rawBase in bases)
            {
                if (string.IsNullOrEmpty(rawBase)) continue;
                string basePath = rawBase;
                if (!Directory.Exists(basePath)) continue;
                foreach (string rel in rels)
                {
                    string dir = rel.Length == 0 ? basePath : Path.Combine(basePath, rel);
                    if (!Directory.Exists(dir)) continue;
                    if (Directory.GetFiles(dir, "katex.min-*.js").Length > 0) return dir;
                    foreach (string storeFile in Directory.GetFiles(dir, "store-*.js"))
                    {
                        try
                        {
                            string storeText = File.ReadAllText(storeFile, new UTF8Encoding(false));
                            if (storeText.Contains("openchamber.i18n.v1") && storeText.Contains("common.language.english")) return dir;
                        }
                        catch { }
                    }
                }
            }
            return null;
        }

        public InstallResult Run()
        {
            root = Path.GetFullPath(options.Root);
            if (!Directory.Exists(root)) Directory.CreateDirectory(root);
            opencodeDir = Path.Combine(root, ".config", "opencode");
            openchamberDir = Path.Combine(root, ".config", "openchamber");
            claudeDir = Path.Combine(root, ".claude");
            backupDir = Path.Combine(openchamberDir, "agent-installer-backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            result.BackupDir = backupDir;

            payloadDir = Path.Combine(Path.GetTempPath(), "openchamber-agent-setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(payloadDir);
            try
            {
                Report(2, "Распаковка пакета…");
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
                {
                    if (resource == null) throw new InvalidOperationException("В установщике не найден встроенный пакет payload.zip");
                    ExtractZip(resource, payloadDir);
                }
                Report(8, "Пакет распакован");

                List<string> selected = ComponentOrder.Where(delegate(string c) { return options.Components.Contains(c); }).ToList();
                if (selected.Count == 0)
                {
                    Warn("Не выбран ни один компонент.");
                    Report(100, "Нечего устанавливать");
                    return result;
                }

                bool hasProviderStep = (options.ProviderKeys != null && options.ProviderKeys.Count > 0) || !string.IsNullOrEmpty((options.OpenAIAdminKey ?? "").Trim());
                int totalSteps = selected.Count + (hasProviderStep ? 1 : 0);
                if (totalSteps < 1) totalSteps = 1;
                int done = 0;
                foreach (string component in selected)
                {
                    string label = Label(component);
                    Log("");
                    Log("== " + label + " ==");
                    try
                    {
                        switch (component)
                        {
                            case "config": InstallConfig(); break;
                            case "skills": InstallSkills(); break;
                            case "themes": InstallThemes(); break;
                            case "extensions": InstallExtensions(); break;
                            case "cua": InstallCua(); break;
                            case "ru": InstallRu(); break;
                            case "strata": InstallStrata(); break;
                        }
                        result.Installed.Add(label);
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add(label + ": " + ex.Message);
                        Log("[ОШИБКА] " + label + ": " + ex.Message);
                    }
                    done++;
                    Report(8 + (int)(92.0 * done / totalSteps), "");
                }

                Log("");
                Log("== Подключение провайдеров по API и оптимизация ==");
                try
                {
                    ConnectProviders();
                    if ((options.ProviderKeys != null && options.ProviderKeys.Count > 0) || !string.IsNullOrEmpty((options.OpenAIAdminKey ?? "").Trim()))
                    {
                        result.Installed.Add("Провайдеры и оптимизация моделей");
                    }
                }
                catch (Exception ex)
                {
                    result.Errors.Add("Провайдеры: " + ex.Message);
                    Log("[ОШИБКА] Провайдеры: " + ex.Message);
                }
                done++;
                Report(8 + (int)(92.0 * done / totalSteps), "");

                try { EnsureUsageExtensionProviders(); }
                catch (Exception ex) { Warn("Не удалось обновить список провайдеров «Использование»: " + ex.Message); }

                LogSetupDiagnostics();
                CopyInstalledReadme();
                Report(100, "Готово");
                Log("");
                if (result.Errors.Count > 0)
                {
                    Log("Установка завершена с ошибками: " + result.Errors.Count + ". Установлено компонентов: " + result.Installed.Count + ".");
                }
                else if (result.Warnings.Count > 0)
                {
                    Log("Установка завершена с предупреждениями: " + result.Warnings.Count + ". Установлено компонентов: " + result.Installed.Count + ".");
                }
                else
                {
                    Log("Установка завершена успешно. Установлено компонентов: " + result.Installed.Count + ".");
                }
                if (result.BackupCreated) Log("Резервные копии: " + backupDir);
                Log("Перезапустите OpenChamber, чтобы изменения вступили в силу.");
            }
            finally
            {
                try { if (Directory.Exists(payloadDir)) Directory.Delete(payloadDir, true); } catch { }
            }
            return result;
        }

        private void Report(int percent, string message)
        {
            if (progress != null) progress(percent, message);
        }

        private void Log(string message)
        {
            if (progress != null) progress(-1, message);
        }

        private void Warn(string message)
        {
            result.Warnings.Add(message);
            Log("[!] " + message);
        }

        private static void ExtractZip(Stream stream, string destination)
        {
            string destFull = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string rel = entry.FullName.Replace('\\', '/');
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;
                    string target = Path.GetFullPath(Path.Combine(destination, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(destFull, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Некорректный путь в архиве: " + entry.FullName);
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target))
                    {
                        input.CopyTo(output);
                    }
                }
            }
        }

        private string BackupFile(string originalPath, string relativeBackupPath)
        {
            if (!File.Exists(originalPath)) return null;
            string dest = Path.Combine(backupDir, relativeBackupPath.Replace('/', Path.DirectorySeparatorChar));
            if (!backedUpFiles.Contains(dest))
            {
                string parent = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(originalPath, dest, true);
                backedUpFiles.Add(dest);
                result.BackupCreated = true;
            }
            return dest;
        }

        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".md", ".txt", ".ps1", ".cmd", ".bat", ".vbs", ".json", ".js", ".mjs", ".ts", ".css", ".html", ".yml", ".yaml", ".modelfile"
        };

        private bool IsTextFile(string path)
        {
            string ext = Path.GetExtension(path);
            if (TextExtensions.Contains(ext)) return true;
            string name = Path.GetFileName(path);
            return name.StartsWith("Modelfile", StringComparison.OrdinalIgnoreCase) || name.Equals(".gitignore", StringComparison.OrdinalIgnoreCase);
        }

        private void CopyFile(string src, string dst, bool adaptText, bool backupExisting, string backupRelative)
        {
            string parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (backupExisting) BackupFile(dst, backupRelative);
            if (adaptText && IsTextFile(src))
            {
                CopyTextAdapted(src, dst);
            }
            else
            {
                if (File.Exists(dst))
                {
                    FileAttributes attrs = File.GetAttributes(dst);
                    if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(dst, attrs & ~FileAttributes.ReadOnly);
                }
                File.Copy(src, dst, true);
            }
        }

        private void CopyTextAdapted(string src, string dst)
        {
            byte[] bytes = File.ReadAllBytes(src);
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
            string rootForward = root.Replace('\\', '/');
            string adapted = text.Replace(@"C:\Users\kot", root).Replace("C:/Users/kot", rootForward);
            if (adapted == text)
            {
                File.Copy(src, dst, true);
                return;
            }
            File.WriteAllText(dst, adapted, new UTF8Encoding(hasBom));
        }

        private int CopyTree(string srcDir, string dstDir, bool adaptText, bool backupExisting, string backupCategory, HashSet<string> preserveExisting)
        {
            if (!Directory.Exists(srcDir)) return 0;
            int count = 0;
            string srcFull = Path.GetFullPath(srcDir).TrimEnd('\\', '/');
            foreach (string file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(srcFull.Length).TrimStart('\\', '/');
                string relForward = rel.Replace('\\', '/');
                string dst = Path.Combine(dstDir, rel);
                if (preserveExisting != null && preserveExisting.Contains(relForward) && File.Exists(dst))
                {
                    Log("[=] Сохранён существующий файл: " + relForward);
                    continue;
                }
                bool backup = backupExisting && File.Exists(dst);
                string backupRel = backupCategory == null ? null : backupCategory + "/" + relForward;
                CopyFile(file, dst, adaptText, backup, backupRel);
                count++;
            }
            return count;
        }

        private static void RemoveOllamaFromConfig(Dictionary<string, object> cfg)
        {
            object providersObj;
            Dictionary<string, object> providers = null;
            if (cfg.TryGetValue("providers", out providersObj)) providers = providersObj as Dictionary<string, object>;
            if (providers != null && providers.ContainsKey("ollama"))
            {
                providers.Remove("ollama");
                if (providers.Count == 0) cfg.Remove("providers");
            }
            object providerObj;
            Dictionary<string, object> provider = null;
            if (cfg.TryGetValue("provider", out providerObj)) provider = providerObj as Dictionary<string, object>;
            if (provider != null && provider.ContainsKey("ollama")) provider.Remove("ollama");
            object agentsObj;
            Dictionary<string, object> agents = null;
            if (cfg.TryGetValue("agents", out agentsObj)) agents = agentsObj as Dictionary<string, object>;
            if (agents != null)
            {
                List<string> removeAgents = new List<string>();
                foreach (KeyValuePair<string, object> pair in agents)
                {
                    Dictionary<string, object> agent = pair.Value as Dictionary<string, object>;
                    if (agent == null) continue;
                    object modelObj;
                    string model = agent.TryGetValue("model", out modelObj) ? modelObj as string : null;
                    if (!string.IsNullOrEmpty(model) && model.StartsWith("ollama/", StringComparison.OrdinalIgnoreCase)) removeAgents.Add(pair.Key);
                }
                foreach (string name in removeAgents) agents.Remove(name);
            }
            string small = cfg.ContainsKey("small_model") ? cfg["small_model"] as string : null;
            if (!string.IsNullOrEmpty(small) && small.StartsWith("ollama/", StringComparison.OrdinalIgnoreCase))
            {
                string mainModel = cfg.ContainsKey("model") ? cfg["model"] as string : null;
                if (!string.IsNullOrEmpty(mainModel) && !mainModel.StartsWith("ollama/", StringComparison.OrdinalIgnoreCase)) cfg["small_model"] = mainModel;
                else cfg.Remove("small_model");
            }
        }

        private static bool ConfigHasStrata(Dictionary<string, object> cfg)
        {
            object obj;
            Dictionary<string, object> providers = cfg.TryGetValue("providers", out obj) ? obj as Dictionary<string, object> : null;
            if (providers != null && providers.ContainsKey("strata")) return true;
            Dictionary<string, object> provider = cfg.TryGetValue("provider", out obj) ? obj as Dictionary<string, object> : null;
            if (provider != null && provider.ContainsKey("strata")) return true;
            string small = cfg.TryGetValue("small_model", out obj) ? obj as string : null;
            if (!string.IsNullOrEmpty(small) && small.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) return true;
            Dictionary<string, object> agents = cfg.TryGetValue("agents", out obj) ? obj as Dictionary<string, object> : null;
            if (agents != null)
            {
                foreach (KeyValuePair<string, object> pair in agents)
                {
                    Dictionary<string, object> agent = pair.Value as Dictionary<string, object>;
                    if (agent == null) continue;
                    object modelObj;
                    string model = agent.TryGetValue("model", out modelObj) ? modelObj as string : null;
                    if (!string.IsNullOrEmpty(model) && model.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static void StripStrataFromConfig(Dictionary<string, object> cfg)
        {
            object providersObj;
            Dictionary<string, object> providers = null;
            if (cfg.TryGetValue("providers", out providersObj)) providers = providersObj as Dictionary<string, object>;
            if (providers != null && providers.ContainsKey("strata"))
            {
                providers.Remove("strata");
                if (providers.Count == 0) cfg.Remove("providers");
            }
            object providerObj;
            Dictionary<string, object> provider = null;
            if (cfg.TryGetValue("provider", out providerObj)) provider = providerObj as Dictionary<string, object>;
            if (provider != null && provider.ContainsKey("strata")) provider.Remove("strata");
            string mainModel = cfg.ContainsKey("model") ? cfg["model"] as string : null;
            if (string.IsNullOrEmpty(mainModel) || mainModel.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) mainModel = "deepseek/deepseek-flash";
            string small = cfg.ContainsKey("small_model") ? cfg["small_model"] as string : null;
            if (!string.IsNullOrEmpty(small) && small.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) cfg["small_model"] = mainModel;
            object agentsObj;
            Dictionary<string, object> agents = null;
            if (cfg.TryGetValue("agents", out agentsObj)) agents = agentsObj as Dictionary<string, object>;
            if (agents == null) return;
            bool deepseek = mainModel.StartsWith("deepseek/deepseek-flash", StringComparison.OrdinalIgnoreCase);
            List<string> removeAgents = new List<string>();
            foreach (KeyValuePair<string, object> pair in agents)
            {
                Dictionary<string, object> agent = pair.Value as Dictionary<string, object>;
                if (agent == null) continue;
                object modelObj;
                string model = agent.TryGetValue("model", out modelObj) ? modelObj as string : null;
                if (string.IsNullOrEmpty(model) || !model.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) continue;
                if (pair.Key.Equals("worker", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("local", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("free", StringComparison.OrdinalIgnoreCase))
                {
                    removeAgents.Add(pair.Key);
                    continue;
                }
                if (deepseek)
                {
                    if (pair.Key.Equals("docs", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("compaction", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("summary", StringComparison.OrdinalIgnoreCase))
                        agent["model"] = "deepseek/deepseek-flash#none";
                    else
                        agent["model"] = "deepseek/deepseek-flash#low";
                }
                else
                {
                    agent["model"] = mainModel;
                }
            }
            foreach (string name in removeAgents) agents.Remove(name);
        }

        private static string GetStrataModelId(Dictionary<string, object> cfg)
        {
            object providersObj;
            Dictionary<string, object> providers = null;
            if (cfg.TryGetValue("providers", out providersObj)) providers = providersObj as Dictionary<string, object>;
            if (providers != null && providers.ContainsKey("strata"))
            {
                Dictionary<string, object> strata = providers["strata"] as Dictionary<string, object>;
                if (strata != null)
                {
                    object modelsObj;
                    Dictionary<string, object> models = null;
                    if (strata.TryGetValue("models", out modelsObj)) models = modelsObj as Dictionary<string, object>;
                    if (models != null && models.Count > 0)
                    {
                        foreach (string key in models.Keys) return key;
                    }
                }
            }
            object smallObj;
            string small = cfg.TryGetValue("small_model", out smallObj) ? smallObj as string : null;
            if (!string.IsNullOrEmpty(small) && small.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) return small.Substring("strata/".Length);
            return "";
        }

        private void InstallConfig()
        {
            Directory.CreateDirectory(opencodeDir);
            string src = Path.Combine(payloadDir, "config");

            CopyFile(Path.Combine(src, "AGENTS.md"), Path.Combine(opencodeDir, "AGENTS.md"), true, true, "opencode/AGENTS.md");
            int commands = 0;
            foreach (string file in Directory.GetFiles(Path.Combine(src, "commands"), "*.md"))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("free.md", StringComparison.OrdinalIgnoreCase)) continue;
                CopyFile(file, Path.Combine(opencodeDir, "commands", name), true, true, "opencode/commands/" + name);
                commands++;
            }
            CopyFile(Path.Combine(src, "output-style.md"), Path.Combine(opencodeDir, "output-style.md"), true, true, "opencode/output-style.md");
            int styles = CopyTree(Path.Combine(src, "output-styles"), Path.Combine(opencodeDir, "output-styles"), true, true, "opencode/output-styles", null);
            int plugins = CopyTree(Path.Combine(src, "plugins"), Path.Combine(opencodeDir, "plugins"), true, true, "opencode/plugins", null);
            int scripts = CopyTree(Path.Combine(src, "scripts"), Path.Combine(opencodeDir, "scripts"), true, true, "opencode/scripts", null);

            string templatePath = Path.Combine(src, "opencode.template.json");
            Dictionary<string, object> template = Json.ParseObject(templatePath);
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            bool existed = File.Exists(configPath);
            Dictionary<string, object> target = existed ? Json.ParseObject(configPath) : new Dictionary<string, object>();
            if (existed) BackupFile(configPath, "opencode/opencode.json");
            Json.Merge(target, template);
            RemoveOllamaFromConfig(target);
            bool strataGpu = StrataPlanner.HasStrataGpu(root);
            if (!strataGpu) StripStrataFromConfig(target);
            Json.SaveObject(configPath, target);
            if (!strataGpu)
            {
                Log("[=] Видеокарта не найдена — интеграция Strata исключена из конфигурации (провайдер strata не настраивается)");
                CleanStrataOverrides(target.ContainsKey("model") ? target["model"] as string : null);
            }

            Log("AGENTS.md, output-style.md установлены");
            Log("Команд: " + commands + ", стилей ответа: " + styles + ", плагинов: " + plugins + ", скриптов: " + scripts);
            if (existed) Log("opencode.json объединён с текущим; существующие API-ключи и MCP сохранены");
            else Log("opencode.json создан из шаблона; API-ключи нужно добавить в OpenChamber или подключить в установщике");
        }

        private void InstallSkills()
        {
            int skills = CopyTree(Path.Combine(payloadDir, "skills"), Path.Combine(opencodeDir, "skills"), false, false, null, null);
            int admin = CopyTree(Path.Combine(payloadDir, "skills-admin"), Path.Combine(opencodeDir, "skills-admin"), true, true, "opencode/skills-admin", null);
            int claude = CopyTree(Path.Combine(payloadDir, "claude"), claudeDir, true, true, "claude", null);
            int agents = CopyTree(Path.Combine(payloadDir, "agents-skills"), Path.Combine(root, ".agents", "skills"), false, false, null, null);
            Log("Навыки OpenCode: " + skills + " файлов (скрытие лишних уже применено)");
            Log("skills-admin: " + admin + " файлов; Claude-режим (.claude): " + claude + " файлов; .agents/skills: " + agents + " файлов");
        }

        private Dictionary<string, object> MakePreferenceValue(object value, long nowMs)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["updatedAt"] = nowMs;
            d["value"] = value;
            return d;
        }

        private void InstallThemes()
        {
            string themesDir = Path.Combine(openchamberDir, "themes");
            CopyTree(Path.Combine(payloadDir, "themes"), themesDir, false, true, "openchamber/themes", null);

            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            bool settingsExisted = File.Exists(settingsPath);
            Dictionary<string, object> settings = settingsExisted ? Json.ParseObject(settingsPath) : new Dictionary<string, object>();
            if (settingsExisted) BackupFile(settingsPath, "openchamber/settings.json");
            settings["lightThemeId"] = "claude-light";
            settings["darkThemeId"] = "claude-dark";
            Json.SaveObject(settingsPath, settings);

            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            bool prefsExisted = File.Exists(prefsPath);
            Dictionary<string, object> prefs = prefsExisted ? Json.ParseObject(prefsPath) : new Dictionary<string, object>();
            if (prefsExisted) BackupFile(prefsPath, "openchamber/preferences.json");
            if (!prefs.ContainsKey("version")) prefs["version"] = 1;
            object fieldsObj;
            Dictionary<string, object> fields = null;
            if (prefs.TryGetValue("fields", out fieldsObj)) fields = fieldsObj as Dictionary<string, object>;
            if (fields == null)
            {
                fields = new Dictionary<string, object>();
                prefs["fields"] = fields;
            }
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            fields["lightThemeId"] = MakePreferenceValue("claude-light", nowMs);
            fields["darkThemeId"] = MakePreferenceValue("claude-dark", nowMs);
            Json.SaveObject(prefsPath, prefs);

            Log("Темы claude-dark.json и claude-light.json установлены");
            Log("В настройках OpenChamber выбраны Claude Dark и Claude Light");
        }

        private static string LeafName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            try { return Path.GetFileName(path.TrimEnd('\\', '/')); }
            catch { return path; }
        }

        private static List<object> AsList(object value)
        {
            List<object> list = new List<object>();
            IEnumerable enumerable = value as IEnumerable;
            if (enumerable != null && !(value is string))
            {
                foreach (object item in enumerable) list.Add(item);
            }
            return list;
        }

        private static Dictionary<string, object> GetOrCreateDict(Dictionary<string, object> parent, string key)
        {
            object value;
            if (parent.TryGetValue(key, out value))
            {
                Dictionary<string, object> existing = value as Dictionary<string, object>;
                if (existing != null) return existing;
            }
            Dictionary<string, object> created = new Dictionary<string, object>();
            parent[key] = created;
            return created;
        }

        private void InstallExtensions()
        {
            string metaPath = Path.Combine(payloadDir, "extensions-meta.json");
            Dictionary<string, object> meta = Json.ParseObject(metaPath);
            Dictionary<string, object> entries = meta["entries"] as Dictionary<string, object>;
            List<object> order = AsList(meta["order"]);

            string extRoot = Path.Combine(openchamberDir, "extensions");
            string registryPath = Path.Combine(openchamberDir, "extensions.json");
            bool registryExisted = File.Exists(registryPath);
            Dictionary<string, object> registry = registryExisted ? Json.ParseObject(registryPath) : new Dictionary<string, object>();

            // paths — массив, а не объект: читаем/создаём отдельно.
            List<object> paths;
            object pathsValue;
            if (registry.TryGetValue("paths", out pathsValue)) paths = AsList(pathsValue);
            else paths = new List<object>();

            Dictionary<string, object> sources = GetOrCreateDict(registry, "sources");
            Dictionary<string, object> gitOrigins = GetOrCreateDict(registry, "gitOrigins");
            Dictionary<string, object> grants = GetOrCreateDict(registry, "capabilityGrants");
            Dictionary<string, object> scopes = GetOrCreateDict(registry, "capabilityScopes");
            Dictionary<string, object> disabled = GetOrCreateDict(registry, "disabledGuests");
            Dictionary<string, object> installedIds = GetOrCreateDict(registry, "installedIds");
            Dictionary<string, object> storageIds = GetOrCreateDict(registry, "storageIds");

            int installed = 0;
            foreach (object orderItem in order)
            {
                string name = orderItem as string;
                if (string.IsNullOrEmpty(name)) continue;
                object metaObj;
                Dictionary<string, object> entry = null;
                if (entries != null && entries.TryGetValue(name, out metaObj)) entry = metaObj as Dictionary<string, object>;
                if (entry == null) continue;
                string src = Path.Combine(payloadDir, "extensions", name);
                if (!Directory.Exists(src))
                {
                    Warn("В пакете нет расширения " + name);
                    continue;
                }
                string dst = Path.Combine(extRoot, name);
                HashSet<string> preserve = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (name.Equals("openai-usage", StringComparison.OrdinalIgnoreCase) || name.Equals("xai-usage", StringComparison.OrdinalIgnoreCase))
                {
                    preserve.Add("config.json");
                }
                CopyTree(src, dst, false, false, null, preserve);
                installed++;

                paths.RemoveAll(delegate(object p) { return LeafName(p as string).Equals(name, StringComparison.OrdinalIgnoreCase); });
                paths.Add(dst);

                RemoveKeysByLeaf(sources, name);
                object sourceObj;
                if (entry.TryGetValue("source", out sourceObj) && sourceObj != null)
                {
                    sources[dst] = sourceObj;
                }

                RemoveKeysByLeaf(gitOrigins, name);
                object urlObj;
                if (entry.TryGetValue("url", out urlObj) && urlObj != null)
                {
                    Dictionary<string, object> origin = new Dictionary<string, object>();
                    origin["url"] = urlObj;
                    origin["gitIdentityId"] = "global";
                    gitOrigins[dst] = origin;
                }

                object grantsObj;
                if (entry.TryGetValue("grants", out grantsObj)) grants[name] = Json.Clone(grantsObj);
                object scopeObj;
                if (entry.TryGetValue("scope", out scopeObj)) scopes[name] = Json.Clone(scopeObj);
                object disabledObj;
                if (entry.TryGetValue("disabledGuest", out disabledObj) && disabledObj is bool && (bool)disabledObj) disabled[name] = true;
                else disabled.Remove(name);

                RemoveKeysByLeaf(installedIds, name);
                installedIds[dst] = name;

                object currentId;
                if (!storageIds.TryGetValue(name, out currentId) || currentId == null || (currentId as string) == "")
                {
                    object storageObj;
                    if (entry.TryGetValue("storageId", out storageObj)) storageIds[name] = storageObj;
                }
                Log("Расширение " + name + " → " + dst);
            }

            // Clean legacy false entries written by older installer versions:
            // disabledGuests schema accepts only literal true values.
            List<string> invalidDisabled = new List<string>();
            foreach (KeyValuePair<string, object> pair in disabled)
            {
                if (!(pair.Value is bool) || !(bool)pair.Value) invalidDisabled.Add(pair.Key);
            }
            foreach (string key in invalidDisabled) disabled.Remove(key);
            if (invalidDisabled.Count > 0) Log("Очищены некорректные записи disabledGuests: " + string.Join(", ", invalidDisabled.ToArray()));

            registry["paths"] = paths.ToArray();
            if (registryExisted) BackupFile(registryPath, "openchamber/extensions.json");
            Json.SaveObject(registryPath, registry);
            Log("Зарегистрировано расширений: " + installed + " в extensions.json");
        }

        private static bool IsListValue(object value)
        {
            return value != null && !(value is string) && value is IEnumerable;
        }

        private static bool EnsureListContainsAny(List<object> list, string[] values)
        {
            bool changed = false;
            foreach (string value in values)
            {
                bool found = false;
                foreach (object item in list)
                {
                    string s = item as string;
                    if (s != null && string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                }
                if (!found) { list.Add(value); changed = true; }
            }
            return changed;
        }

        private static readonly string[] DefaultUsageProviders = new string[]
        {
            "claude", "cline-pass", "codex", "cursor", "github-copilot", "google", "antigravity",
            "kimi-for-coding", "nano-gpt", "openrouter", "zai-coding-plan", "zhipuai-coding-plan",
            "minimax-cn-coding-plan", "minimax-coding-plan", "ollama-cloud", "wafer", "opencode-go",
            "opencode", "deepinfra", "exe-dev", "hyper", "neuralwatt", "kilo", "zenmux", "mistral",
            "deepseek", "xai", "ext-openai-usage", "ext-xai-usage"
        };

        // OpenChamber keeps a saved list of providers shown in the "Usage" section.
        // Existing profiles may have a list from before ext-openai-usage / ext-xai-usage
        // existed, which hides the usage extensions even when they are installed and running.
        private void EnsureUsageExtensionProviders()
        {
            string[] ids = new string[] { "ext-openai-usage", "ext-xai-usage" };
            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            bool settingsExisted = File.Exists(settingsPath);
            Dictionary<string, object> settings = settingsExisted ? Json.ParseObject(settingsPath) : new Dictionary<string, object>();
            object listObj;
            bool settingsChanged = false;
            if (settings.TryGetValue("usageDropdownProviders", out listObj) && IsListValue(listObj))
            {
                List<object> list = AsList(listObj);
                if (EnsureListContainsAny(list, ids))
                {
                    settings["usageDropdownProviders"] = list.ToArray();
                    settingsChanged = true;
                }
            }
            else
            {
                settings["usageDropdownProviders"] = DefaultUsageProviders;
                settingsChanged = true;
            }
            if (settingsChanged)
            {
                Directory.CreateDirectory(openchamberDir);
                if (settingsExisted) BackupFile(settingsPath, "openchamber/settings.json");
                Json.SaveObject(settingsPath, settings);
                Log("[OK] Список провайдеров «Использование» обновлён в settings.json");
            }

            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            bool prefsExisted = File.Exists(prefsPath);
            Dictionary<string, object> prefs = prefsExisted ? Json.ParseObject(prefsPath) : new Dictionary<string, object>();
            if (!prefs.ContainsKey("version")) prefs["version"] = 1;
            Dictionary<string, object> fields = GetOrCreateDict(prefs, "fields");
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            object fieldObj;
            Dictionary<string, object> field = null;
            if (fields.TryGetValue("usageDropdownProviders", out fieldObj)) field = fieldObj as Dictionary<string, object>;
            bool prefsChanged = false;
            if (field == null)
            {
                field = new Dictionary<string, object>();
                field["updatedAt"] = nowMs;
                field["value"] = DefaultUsageProviders;
                fields["usageDropdownProviders"] = field;
                prefsChanged = true;
            }
            else
            {
                object valObj;
                if (field.TryGetValue("value", out valObj) && IsListValue(valObj))
                {
                    List<object> list = AsList(valObj);
                    if (EnsureListContainsAny(list, ids))
                    {
                        field["value"] = list.ToArray();
                        field["updatedAt"] = nowMs;
                        prefsChanged = true;
                    }
                }
                else
                {
                    field["value"] = DefaultUsageProviders;
                    field["updatedAt"] = nowMs;
                    prefsChanged = true;
                }
            }
            if (prefsChanged)
            {
                Directory.CreateDirectory(openchamberDir);
                if (prefsExisted) BackupFile(prefsPath, "openchamber/preferences.json");
                Json.SaveObject(prefsPath, prefs);
                Log("[OK] Список провайдеров «Использование» обновлён в preferences.json");
            }
        }

        private static void RemoveKeysByLeaf(Dictionary<string, object> dict, string name)
        {
            List<string> toRemove = new List<string>();
            foreach (string key in dict.Keys)
            {
                if (LeafName(key).Equals(name, StringComparison.OrdinalIgnoreCase)) toRemove.Add(key);
            }
            foreach (string key in toRemove) dict.Remove(key);
        }

        private void InstallRu()
        {
            string src = Path.Combine(payloadDir, "ru-patch");
            string dst = Path.Combine(openchamberDir, "ru-patch");
            string[] files = new string[] { "ru-RU.js", "ru-flavor.js", "reapply.js", "native-ru.js", "autostart.js", "watch-ru.js", "install-ru.cmd", "uninstall-ru.cmd", "README.md", "LICENSE" };
            Directory.CreateDirectory(dst);
            int copied = 0;
            foreach (string name in files)
            {
                string from = Path.Combine(src, name);
                if (!File.Exists(from)) continue;
                File.Copy(from, Path.Combine(dst, name), true);
                copied++;
            }
            Log("Комплект русификатора установлен в " + dst + " (" + copied + " файлов, включая watch-ru.js и autostart.js)");
            ApplyRuPatch(dst);
        }

        private static string ReplaceFirst(string text, string oldValue, string newValue)
        {
            int index = text.IndexOf(oldValue, StringComparison.Ordinal);
            if (index < 0) return text;
            return text.Substring(0, index) + newValue + text.Substring(index + oldValue.Length);
        }

        private void BackupVersioned(string assets, string fileName, string backupDir)
        {
            string dest = Path.Combine(backupDir, fileName);
            if (File.Exists(dest)) return;
            Directory.CreateDirectory(backupDir);
            File.Copy(Path.Combine(assets, fileName), dest, true);
        }

        private string FindNodeExe()
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in pathEnv.Split(';'))
            {
                string dir = raw.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    string candidate = Path.Combine(dir, "node.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            string[] extras = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "nodejs", "node.exe"),
                Path.Combine(root, "AppData", "Local", "Programs", "nodejs", "node.exe")
            };
            foreach (string candidate in extras)
            {
                if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private string DeriveAppBase(string assets)
        {
            string[] suffixes = new string[] { @"\resources\web-dist\assets", @"\web-dist\assets", @"\assets" };
            foreach (string suffix in suffixes)
            {
                if (assets.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    string basePath = assets.Substring(0, assets.Length - suffix.Length);
                    if (basePath.Length > 0) return basePath;
                }
            }
            return assets;
        }

        // Повторяет актуальный reapply.js (OpenChamber 2.10.1+): словари, список языков,
        // подписи, определение локали, загрузчик ru-flavor, карта локалей, backup-auto\<бандл>.
        private void ApplyRuPatch(string kitDir)
        {
            string assets = FindAssets(options.AppPath, root);
            if (assets == null)
            {
                Warn("OpenChamber не найдена (или не указана папка) — русификатор скопирован, но патч не применён. Укажите папку OpenChamber и запустите установщик снова.");
                return;
            }
            Log("OpenChamber assets: " + assets);
            UTF8Encoding utf8NoBom = new UTF8Encoding(false);
            bool changedAny = false;

            string[] katexFiles = Directory.GetFiles(assets, "katex.min-*.js");
            string storeName = null;
            if (katexFiles.Length == 0)
            {
                // OpenChamber 2.12+: базовый словарь и загрузчик локалей лежат в store-*.js.
                foreach (string storeFile in Directory.GetFiles(assets, "store-*.js"))
                {
                    string storeText = File.ReadAllText(storeFile, utf8NoBom);
                    if (storeText.Contains("openchamber.i18n.v1") && storeText.Contains("common.language.english"))
                    {
                        storeName = Path.GetFileName(storeFile);
                        break;
                    }
                }
                if (storeName == null)
                    throw new InvalidOperationException("В assets не найден бандл локализации (katex.min-*.js или store-*.js) — патч локализации не применён.");
            }
            string katexName = katexFiles.Length > 0 ? Path.GetFileName(katexFiles[0]) : null;
            string katexPath = katexName != null ? Path.Combine(assets, katexName) : null;
            string markerName = katexName ?? storeName;
            string backupDir = Path.Combine(kitDir, "backup-auto", Path.GetFileNameWithoutExtension(markerName));

            // 1. Словари.
            foreach (string name in new string[] { "ru-RU.js", "ru-flavor.js" })
            {
                string src = Path.Combine(kitDir, name);
                string dest = Path.Combine(assets, name);
                if (!File.Exists(src))
                {
                    if (name == "ru-RU.js") throw new InvalidOperationException("В комплекте русификатора нет ru-RU.js");
                    Warn("ru-flavor.js отсутствует в комплекте — пропускаю");
                    continue;
                }
                bool same = false;
                if (File.Exists(dest))
                {
                    byte[] a = File.ReadAllBytes(src);
                    byte[] b = File.ReadAllBytes(dest);
                    same = a.SequenceEqual(b);
                }
                if (!same)
                {
                    File.Copy(src, dest, true);
                    changedAny = true;
                    Log("[OK] словарь " + name + " записан");
                }
                else
                {
                    Log("[=] словарь " + name + " актуален");
                }
            }

            List<string> errors = new List<string>();
            if (storeName != null)
            {
                // 2'. OpenChamber 2.12+: стор с базовым словарём, локалями и загрузчиком ru-flavor.
                string storePath = Path.Combine(assets, storeName);
                string originalStore = File.ReadAllText(storePath, utf8NoBom);
                string storeText = originalStore;

                // список языков
                Match storeList = Regex.Match(storeText, "\\[`en`,`de`,`fr`[^\\]]*\\]");
                if (!storeList.Success)
                {
                    Warn("список языков не найден в " + storeName + " (возможно, изменился формат)");
                }
                else if (storeList.Value.Contains("`ru`"))
                {
                    Log("[=] \"ru\" уже в списке языков");
                }
                else
                {
                    string newList = storeList.Value.Substring(0, storeList.Value.Length - 1) + ",`ru`]";
                    storeText = storeText.Substring(0, storeList.Index) + newList + storeText.Substring(storeList.Index + storeList.Length);
                    Log("[OK] язык \"ru\" добавлен в список языков");
                }

                // карта подписей языков
                Match storeLabelMap = Regex.Match(storeText, "\\{en:`common\\.language\\.english`,fr:[^}]*\\}");
                if (!storeLabelMap.Success)
                {
                    Warn("карта подписей языков не найдена в " + storeName);
                }
                else if (storeLabelMap.Value.Contains("ru:`common.language.russian`"))
                {
                    Log("[=] подпись языка ru уже в карте");
                }
                else
                {
                    string newMap = storeLabelMap.Value.Substring(0, storeLabelMap.Value.Length - 1) + ",ru:`common.language.russian`}";
                    storeText = storeText.Substring(0, storeLabelMap.Index) + newMap + storeText.Substring(storeLabelMap.Index + storeLabelMap.Length);
                    Log("[OK] подпись языка ru добавлена в карту");
                }

                // подпись «Русский» в базовом словаре
                if (storeText.Contains("\"common.language.russian\""))
                {
                    Log("[=] подпись common.language.russian уже в базовом словаре");
                }
                else
                {
                    string storeAnchor = "\"common.language.english\":`English`,";
                    if (storeText.Contains(storeAnchor))
                    {
                        storeText = ReplaceFirst(storeText, storeAnchor, storeAnchor + "\"common.language.russian\":`Русский`,");
                        Log("[OK] подпись «Русский» добавлена в базовый словарь");
                    }
                    else
                    {
                        Warn("якорь common.language.english не найден в " + storeName);
                    }
                }

                // определение локали ru / ru-*
                if (storeText.Contains("return`ru`"))
                {
                    Log("[=] определение локали ru уже есть");
                }
                else
                {
                    string storeDetectAnchor = "if(t2.startsWith(`en`))return`en`;";
                    if (storeText.Contains(storeDetectAnchor))
                    {
                        storeText = ReplaceFirst(storeText, storeDetectAnchor, storeDetectAnchor + "if(t2===`ru`||t2.startsWith(`ru-`))return`ru`;");
                        Log("[OK] определение локали ru добавлено");
                    }
                    else
                    {
                        Warn("функция определения локали не найдена в " + storeName);
                    }
                }

                // загрузчик словаря ru-RU.js
                if (storeText.Contains("import(\"./ru-RU.js\")"))
                {
                    Log("[=] ветка импорта ru-RU.js уже подключена: " + storeName);
                }
                else
                {
                    Match storeImport = Regex.Match(storeText, "e2===`gl`\\?await ([\\w$]+)\\(\\(\\)=>import\\(\"\\.\\/gl-[^\"]+\"\\),\\[\\]\\):\\{dict:U\\}\\)\\.dict");
                    if (!storeImport.Success)
                    {
                        errors.Add("не найден динамический import словарей в " + storeName);
                    }
                    else
                    {
                        string anchor = storeImport.Value;
                        string suffix = ":{dict:U}).dict";
                        string repl = anchor.Substring(0, anchor.Length - suffix.Length)
                            + ":e2===`ru`?await " + storeImport.Groups[1].Value + "(()=>import(\"./ru-RU.js\"),[]):{dict:U}).dict";
                        storeText = ReplaceFirst(storeText, anchor, repl);
                        Log("[OK] подключён словарь ru-RU.js: " + storeName);
                    }
                }

                if (errors.Count == 0 && storeText != originalStore)
                {
                    BackupVersioned(assets, storeName, backupDir);
                    File.WriteAllText(storePath, storeText, utf8NoBom);
                    changedAny = true;
                }

                // загрузчик шутливых фраз (flavor) в penDragRelay-*.js
                string[] penFiles = Directory.GetFiles(assets, "penDragRelay-*.js");
                if (penFiles.Length == 0)
                {
                    Warn("penDragRelay-*.js не найден (шутливые фразы не подключены)");
                }
                else
                {
                    string penName = Path.GetFileName(penFiles[0]);
                    string penPath = Path.Combine(assets, penName);
                    string penText = File.ReadAllText(penPath, utf8NoBom);
                    if (penText.Contains("import(\"./ru-flavor.js\")"))
                    {
                        Log("[=] ru-flavor.js уже подключён: " + penName);
                    }
                    else
                    {
                        Match penMap = Regex.Match(penText, "de:\\(\\)=>([\\w$]+)\\(\\(\\)=>import\\(\"\\.\\/de-[^\"]+\"\\),\\[\\]\\)");
                        if (!penMap.Success)
                        {
                            Warn("загрузчик ru-flavor.js не найден в " + penName);
                        }
                        else
                        {
                            string addition = ",ru:()=>" + penMap.Groups[1].Value + "(()=>import(\"./ru-flavor.js\"),[])";
                            string patchedPen = ReplaceFirst(penText, penMap.Value, penMap.Value + addition);
                            if (patchedPen != penText)
                            {
                                BackupVersioned(assets, penName, backupDir);
                                File.WriteAllText(penPath, patchedPen, utf8NoBom);
                                changedAny = true;
                                Log("[OK] ru-flavor.js подключён: " + penName);
                            }
                        }
                    }
                }
            }
            else
            {
            // 2. katex.min-*.js
            string original = File.ReadAllText(katexPath, utf8NoBom);
            string text = original;

            // 2a. ветка e==="ru" в динамическом import словарей.
            if (text.Contains("import(\"./ru-RU.js\")"))
            {
                Log("[=] ветка импорта ru-RU.js уже подключена: " + katexName);
            }
            else
            {
                Match probe = Regex.Match(text, @"await ([\w$]+)\(\(\)=>import\(""\./(?:de|he|fr|gl|uk|it|nl)-[^""]+""\),\[\]\)");
                int end = probe.Success ? text.IndexOf(":{dict:", probe.Index, StringComparison.Ordinal) : -1;
                if (!probe.Success || end == -1)
                {
                    errors.Add("не найден динамический import словарей в " + katexName);
                }
                else
                {
                    text = text.Substring(0, end) + ":e===\"ru\"?await " + probe.Groups[1].Value + "(()=>import(\"./ru-RU.js\"),[])" + text.Substring(end);
                    Log("[OK] подключён словарь ru-RU.js: " + katexName);
                }
            }

            // 2b. список доступных языков (LOCALES).
            Match langList = Regex.Match(text, "\\[\"en\",\"de\",\"fr\",[^\\]]*\\]");
            if (!langList.Success)
            {
                Warn("список языков не найден в " + katexName + " (возможно, изменился формат)");
            }
            else if (langList.Value.Contains("\"ru\""))
            {
                Log("[=] \"ru\" уже в списке языков");
            }
            else
            {
                string newList = langList.Value.Substring(0, langList.Value.Length - 1) + ",\"ru\"]";
                text = text.Substring(0, langList.Index) + newList + text.Substring(langList.Index + langList.Length);
                Log("[OK] язык \"ru\" добавлен в список языков");
            }

            // 2c. карта подписей языков.
            Match labelMap = Regex.Match(text, "\\{en:\"common\\.language\\.english\",[^}]*\\}");
            if (!labelMap.Success)
            {
                Warn("карта подписей языков не найдена в " + katexName);
            }
            else if (labelMap.Value.Contains("ru:\"common.language.russian\""))
            {
                Log("[=] подпись языка ru уже в карте");
            }
            else
            {
                string newMap = labelMap.Value.Substring(0, labelMap.Value.Length - 1) + ",ru:\"common.language.russian\"}";
                text = text.Substring(0, labelMap.Index) + newMap + text.Substring(labelMap.Index + labelMap.Length);
                Log("[OK] подпись языка ru добавлена в карту");
            }

            // 2d. подпись для русского в базовом словаре (в списке показываем «Русский»).
            string ruLabel = "\"common.language.russian\":\"\\u0420\\u0443\\u0441\\u0441\\u043a\\u0438\\u0439\"";
            if (text.Contains(ruLabel))
            {
                Log("[=] подпись common.language.russian уже в базовом словаре");
            }
            else if (text.Contains("\"common.language.russian\":\"Russian\""))
            {
                text = ReplaceFirst(text, "\"common.language.russian\":\"Russian\"", ruLabel);
                Log("[OK] подпись в списке языков исправлена на «Русский»");
            }
            else
            {
                string anchor = "\"common.language.english\":\"English\",";
                if (text.Contains(anchor))
                {
                    text = ReplaceFirst(text, anchor, anchor + ruLabel + ",");
                    Log("[OK] подпись «Русский» добавлена в базовый словарь");
                }
                else
                {
                    Warn("базовый словарь с common.language.english не найден в " + katexName);
                }
            }

            // 2e. определение локали из языка системы/настроек (ru, ru-RU, ru_RU).
            if (text.Contains("return\"ru\""))
            {
                Log("[=] определение локали ru уже есть");
            }
            else
            {
                string anchor = "if(t.startsWith(\"en\"))return\"en\";";
                if (text.Contains(anchor))
                {
                    text = ReplaceFirst(text, anchor, anchor + "if(t===\"ru\"||t.startsWith(\"ru-\"))return\"ru\";");
                    Log("[OK] определение локали ru добавлено");
                }
                else
                {
                    Warn("функция определения локали не найдена в " + katexName);
                }
            }

            if (errors.Count == 0 && text != original)
            {
                BackupVersioned(assets, katexName, backupDir);
                File.WriteAllText(katexPath, text, utf8NoBom);
                changedAny = true;
            }

            // 2f. загрузчик шутливых фраз ru-flavor.js.
            string[] allJs = Directory.GetFiles(assets, "*.js");
            string flavorAnchorPattern = @"de:\(\)=>([\w$]+)\(\(\)=>import\(""\./de-[^""]+""\),\[\]\)";
            bool flavorFound = false;
            foreach (string full in allJs)
            {
                string name = Path.GetFileName(full);
                if (name == katexName || name.StartsWith("ru-") || name.StartsWith("vendor-")) continue;
                if (Regex.IsMatch(name, "^(share-document|sw)\\.js$")) continue;
                if (Regex.IsMatch(name, "^(ar|de|es|fr|gl|he|it|ja|ko|nl|pl|pt-BR|tr|uk|zh-CN|zh-TW)-[A-Za-z0-9_-]+\\.js$")) continue;
                long size = new FileInfo(full).Length;
                if (size <= 300 * 1024 || size >= 12 * 1024 * 1024) continue;
                string t;
                try { t = File.ReadAllText(full, utf8NoBom); }
                catch { continue; }
                Match map = Regex.Match(t, flavorAnchorPattern);
                if (!map.Success) continue;
                flavorFound = true;
                if (t.Contains("import(\"./ru-flavor.js\")"))
                {
                    Log("[=] ru-flavor.js уже подключён: " + name);
                }
                else
                {
                    string anchor = map.Value;
                    string addition = ",ru:()=>" + map.Groups[1].Value + "(()=>import(\"./ru-flavor.js\"),[])";
                    string patched = ReplaceFirst(t, anchor, anchor + addition);
                    if (patched != t)
                    {
                        BackupVersioned(assets, name, backupDir);
                        File.WriteAllText(full, patched, utf8NoBom);
                        changedAny = true;
                        Log("[OK] ru-flavor.js подключён: " + name);
                    }
                }
                break;
            }
            if (!flavorFound) Warn("загрузчик ru-flavor.js не найден (переключение может работать без шутливых фраз)");

            // 3. карта локалей ru -> ru-RU (обычно в index-*.js).
            List<string> jsNames = new List<string>();
            foreach (string full in allJs)
            {
                string name = Path.GetFileName(full);
                if (name == katexName || name.StartsWith("ru-")) continue;
                jsNames.Add(name);
            }
            List<string> indexNames = jsNames.Where(delegate(string n) { return Regex.IsMatch(n, "^index-.*\\.js$"); }).ToList();
            bool mapFound = false;
            foreach (string name in indexNames)
            {
                if (File.ReadAllText(Path.Combine(assets, name), utf8NoBom).Contains("ru:\"ru-RU\"")) { mapFound = true; break; }
            }
            if (mapFound)
            {
                Log("[=] карта локалей уже содержит ru:\"ru-RU\"");
            }
            else
            {
                string target = null;
                foreach (string name in indexNames)
                {
                    string t = File.ReadAllText(Path.Combine(assets, name), utf8NoBom);
                    if (t.Contains("en:\"en-US\"") && t.Contains("de:\"de-DE\"")) { target = name; break; }
                }
                if (target == null)
                {
                    foreach (string name in jsNames)
                    {
                        if (Regex.IsMatch(name, "^(katex\\.min|vendor-|share-document|sw)")) continue;
                        string full = Path.Combine(assets, name);
                        if (new FileInfo(full).Length > 2000000) continue;
                        string t = File.ReadAllText(full, utf8NoBom);
                        if (t.Contains("en:\"en-US\"") && t.Contains("de:\"de-DE\"") && t.Contains("\"zh-CN\":\"zh-CN\"")) { target = name; break; }
                    }
                }
                if (target != null)
                {
                    string full = Path.Combine(assets, target);
                    string t = File.ReadAllText(full, utf8NoBom);
                    string patched = ReplaceFirst(t, "en:\"en-US\",", "en:\"en-US\",ru:\"ru-RU\",");
                    if (patched != t)
                    {
                        BackupVersioned(assets, target, backupDir);
                        File.WriteAllText(full, patched, utf8NoBom);
                        changedAny = true;
                        Log("[OK] карта локалей: ru:\"ru-RU\" — " + target);
                    }
                    else
                    {
                        Warn("не удалось добавить ru:\"ru-RU\" в " + target);
                    }
                }
                else
                {
                    Warn("файл с картой локалей не найден (необязательно)");
                }
            }
            }

            if (errors.Count > 0)
            {
                foreach (string e in errors) Log("[X] " + e);
                throw new InvalidOperationException(string.Join("; ", errors.ToArray()));
            }
            if (changedAny)
            {
                Log("[OK] Русская локализация применена. Перезапустите OpenChamber и выберите «Русский» в Настройках → Внешний вид → Локализация → Язык.");
            }
            else
            {
                Log("[=] Русская локализация уже на месте.");
            }
            InstallRuWatcher(kitDir, assets);
        }

        // Аналог autostart.js: скрытый VBS в автозагрузке + запуск watch-ru.js сейчас.
        private void InstallRuWatcher(string kitDir, string assets)
        {
            string nodeExe = FindNodeExe();
            if (nodeExe == null)
            {
                Warn("Node.js 18+ не найден: сторож автообновления локализации не установлен. Патч применён, но после обновления OpenChamber локализацию нужно переприменить вручную.");
                return;
            }

            string pidFile = Path.Combine(kitDir, "watch-ru.pid");
            try
            {
                if (File.Exists(pidFile))
                {
                    int oldPid;
                    if (int.TryParse(File.ReadAllText(pidFile).Trim(), out oldPid))
                    {
                        try
                        {
                            Process old = Process.GetProcessById(oldPid);
                            if (!old.HasExited && old.ProcessName.Equals("node", StringComparison.OrdinalIgnoreCase))
                            {
                                old.Kill();
                                old.WaitForExit(1000);
                            }
                        }
                        catch { }
                    }
                    File.Delete(pidFile);
                }
            }
            catch { }

            string configFile = Path.Combine(kitDir, "watch-config.json");
            if (!string.IsNullOrEmpty(options.AppPath))
            {
                Dictionary<string, object> watcherConfig = new Dictionary<string, object>();
                watcherConfig["appDir"] = DeriveAppBase(assets);
                Json.SaveObject(configFile, watcherConfig);
            }
            else
            {
                try { if (File.Exists(configFile)) File.Delete(configFile); } catch { }
            }

            string startupDir = Path.Combine(root, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs", "Startup");
            Directory.CreateDirectory(startupDir);
            string vbsPath = Path.Combine(startupDir, "OpenChamber RU AutoPatch.vbs");
            string watcherPath = Path.Combine(kitDir, "watch-ru.js");
            string command = "\"" + nodeExe + "\" \"" + watcherPath + "\"";
            string vbs = "Set sh = CreateObject(\"WScript.Shell\")\r\nsh.Run \"" + command.Replace("\"", "\"\"") + "\", 0, False\r\n";
            byte[] textBytes = Encoding.Unicode.GetBytes(vbs);
            byte[] bytes = new byte[2 + textBytes.Length];
            bytes[0] = 0xFF;
            bytes[1] = 0xFE;
            Buffer.BlockCopy(textBytes, 0, bytes, 2, textBytes.Length);
            BackupFile(vbsPath, "startup/OpenChamber RU AutoPatch.vbs");
            File.WriteAllBytes(vbsPath, bytes);
            Log("[OK] Автозагрузка сторожа локализации: " + vbsPath);

            bool realProfile = string.Equals(
                Path.GetFullPath(root).TrimEnd('\\'),
                Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
            if (!realProfile)
            {
                Log("[=] Тестовый профиль: запуск сторожа отложен (VBS и watch-config.json подготовлены)");
                return;
            }
            try
            {
                string wscript = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wscript.exe");
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = wscript;
                psi.Arguments = "//B //Nologo \"" + vbsPath + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WorkingDirectory = kitDir;
                Process.Start(psi);
                Log("[OK] Сторож автообновления локализации запущен (watch-ru.js)");
            }
            catch (Exception ex)
            {
                Warn("Не удалось запустить сторожа локализации: " + ex.Message);
            }
        }

        private static bool SameFileContent(string first, string second)
        {
            try
            {
                FileInfo a = new FileInfo(first);
                FileInfo b = new FileInfo(second);
                if (a.Length != b.Length) return false;
                using (FileStream sa = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream sb = new FileStream(second, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] ba = new byte[65536];
                    byte[] bb = new byte[65536];
                    while (true)
                    {
                        int na = sa.Read(ba, 0, ba.Length);
                        int nb = sb.Read(bb, 0, bb.Length);
                        if (na != nb) return false;
                        if (na == 0) return true;
                        for (int i = 0; i < na; i++)
                        {
                            if (ba[i] != bb[i]) return false;
                        }
                    }
                }
            }
            catch { return false; }
        }

        // Останавливает только процессы CUA Driver, запущенные из целевого профиля
        // (чтобы не трогать другой профиль при установке в песочницу или рядом).
        private bool StopCuaProcesses()
        {
            string rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            string actualProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool realProfile = string.Equals(Path.GetFullPath(root).TrimEnd('\\'), Path.GetFullPath(actualProfile).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            int currentSession = -1;
            try { currentSession = Process.GetCurrentProcess().SessionId; } catch { }
            bool killed = false;
            foreach (string name in new string[] { "cua-driver", "cua-driver-uia", "cua-cursor-theme" })
            {
                Process[] processes;
                try { processes = Process.GetProcessesByName(name); }
                catch { continue; }
                foreach (Process p in processes)
                {
                    try
                    {
                        string path = null;
                        try { path = p.MainModule.FileName; } catch { }
                        if (string.IsNullOrEmpty(path))
                        {
                            // Фоновый daemon CUA Driver может скрывать путь к исполняемому файлу.
                            // При установке в реальный профиль останавливаем такие процессы
                            // этой же сессии; в тестовой песочнице чужие процессы не трогаем.
                            if (!realProfile) continue;
                            try { if (currentSession >= 0 && p.SessionId != currentSession) continue; } catch { }
                        }
                        else
                        {
                            string fullPath = Path.GetFullPath(path);
                            if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        if (!p.HasExited)
                        {
                            p.Kill();
                            killed = true;
                        }
                        try { p.WaitForExit(3000); } catch { }
                    }
                    catch { }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            return killed;
        }

        private void InstallCua()
        {
            string src = Path.Combine(payloadDir, "cua-driver");
            string release = Path.Combine(src, "release");
            string binDir = Path.Combine(root, "AppData", "Local", "Programs", "Cua", "cua-driver", "bin");
            Directory.CreateDirectory(binDir);
            if (StopCuaProcesses())
            {
                Log("Остановлены запущенные процессы CUA Driver, чтобы обновить файлы");
                Thread.Sleep(500);
            }
            int copied = 0;
            int kept = 0;
            foreach (string file in Directory.GetFiles(release, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(release.Length).TrimStart('\\', '/');
                string dst = Path.Combine(binDir, rel);
                try
                {
                    CopyFile(file, dst, false, false, null);
                    copied++;
                }
                catch (IOException ex)
                {
                    if (File.Exists(dst))
                    {
                        if (SameFileContent(file, dst))
                        {
                            Log("[=] CUA Driver: " + rel + " уже актуален (файл используется процессом)");
                        }
                        else
                        {
                            Warn("CUA Driver: не удалось обновить " + rel + " (" + ex.Message + ") — оставлена существующая версия; закройте OpenChamber и повторите установку.");
                        }
                        kept++;
                    }
                    else throw;
                }
                catch (UnauthorizedAccessException ex)
                {
                    if (File.Exists(dst))
                    {
                        if (SameFileContent(file, dst))
                        {
                            Log("[=] CUA Driver: " + rel + " уже актуален (файл используется процессом)");
                        }
                        else
                        {
                            Warn("CUA Driver: не удалось обновить " + rel + " (" + ex.Message + ") — оставлена существующая версия; закройте OpenChamber и повторите установку.");
                        }
                        kept++;
                    }
                    else throw;
                }
            }
            string exePath = Path.Combine(binDir, "cua-driver.exe");
            if (!File.Exists(exePath)) throw new InvalidOperationException("cua-driver.exe не найден после установки");
            string skillSrc = Path.Combine(src, "skills", "cua-driver");
            string skillDst = Path.Combine(root, ".cua-driver", "skills", "cua-driver");
            int skills = CopyTree(skillSrc, skillDst, false, true, "cua-driver/skills", null);
            string version = "";
            string versionFile = Path.Combine(src, "version.txt");
            if (File.Exists(versionFile)) version = File.ReadAllText(versionFile).Trim();
            Log("CUA Driver" + (version.Length > 0 ? " " + version : "") + " установлен: " + binDir + " (" + copied + " файлов" + (kept > 0 ? ", сохранено существующих: " + kept : "") + ")");
            Log("Навыки CUA Driver: " + skills + " файлов в " + skillDst);

            Directory.CreateDirectory(opencodeDir);
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            bool existed = File.Exists(configPath);
            Dictionary<string, object> cfg = existed ? Json.ParseObject(configPath) : new Dictionary<string, object>();
            if (existed) BackupFile(configPath, "opencode/opencode.json");
            Dictionary<string, object> mcp = GetOrCreateDict(cfg, "mcp");
            Dictionary<string, object> servers = GetOrCreateDict(mcp, "servers");
            object existingEntryObj;
            Dictionary<string, object> entry = null;
            if (servers.TryGetValue("cua-driver", out existingEntryObj)) entry = existingEntryObj as Dictionary<string, object>;
            if (entry == null) entry = new Dictionary<string, object>();
            entry["type"] = "local";
            entry["command"] = new object[] { exePath, "mcp" };
            servers["cua-driver"] = entry;
            Json.SaveObject(configPath, cfg);
            Log("MCP-подключение cua-driver прописано в opencode.json: " + exePath + " mcp");
        }

        private string OpenCodeDbPath
        {
            get { return Path.Combine(root, ".local", "share", "opencode", "opencode.db"); }
        }

        private static string SqlEscape(string value)
        {
            return (value ?? "").Replace("'", "''");
        }

        private string RunSqlite(string sql)
        {
            string exe = Path.Combine(payloadDir, "tools", "sqlite3.exe");
            if (!File.Exists(exe)) throw new InvalidOperationException("В установщике отсутствует tools\\sqlite3.exe");
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = exe;
            psi.Arguments = "\"" + OpenCodeDbPath + "\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardInput.Write(sql);
                p.StandardInput.Close();
                string output = p.StandardOutput.ReadToEnd();
                string error = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                    throw new Exception("sqlite3 не завершился за 15 с");
                }
                if (p.ExitCode != 0) throw new Exception("sqlite3: " + (error.Trim().Length > 0 ? error.Trim() : "код " + p.ExitCode));
                return output;
            }
        }

        private static string RandomId(int length)
        {
            const string alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";
            byte[] bytes = new byte[length];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider()) rng.GetBytes(bytes);
            StringBuilder sb = new StringBuilder(length);
            for (int i = 0; i < length; i++) sb.Append(alphabet[bytes[i] % alphabet.Length]);
            return sb.ToString();
        }

        private bool ProviderConnectedInDb(string id)
        {
            string db = OpenCodeDbPath;
            string exe = Path.Combine(payloadDir, "tools", "sqlite3.exe");
            if (!File.Exists(db) || !File.Exists(exe)) return false;
            try
            {
                string output = RunSqlite("SELECT CASE WHEN EXISTS(SELECT 1 FROM credential WHERE integration_id='" + SqlEscape(id) + "' AND active=1) THEN 1 ELSE 0 END;\n");
                return output.Trim().StartsWith("1");
            }
            catch { return false; }
        }

        private bool ConfigHasProviderKey(Dictionary<string, object> cfg, string id)
        {
            object providerObj, pObj, optionsObj, keyObj;
            if (!cfg.TryGetValue("provider", out providerObj)) return false;
            Dictionary<string, object> provider = providerObj as Dictionary<string, object>;
            if (provider == null || !provider.TryGetValue(id, out pObj)) return false;
            Dictionary<string, object> p = pObj as Dictionary<string, object>;
            if (p == null || !p.TryGetValue("options", out optionsObj)) return false;
            Dictionary<string, object> options = optionsObj as Dictionary<string, object>;
            if (options == null || !options.TryGetValue("apiKey", out keyObj)) return false;
            string key = keyObj as string;
            return !string.IsNullOrEmpty(key);
        }

        private void SaveProviderCredential(ProviderSpec spec, string key)
        {
            Directory.CreateDirectory(opencodeDir);
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            bool existed = File.Exists(configPath);
            Dictionary<string, object> cfg = existed ? Json.ParseObject(configPath) : new Dictionary<string, object>();
            if (existed) BackupFile(configPath, "opencode/opencode.json");
            Dictionary<string, object> provider = GetOrCreateDict(cfg, "provider");
            Dictionary<string, object> p = GetOrCreateDict(provider, spec.Id);
            Dictionary<string, object> options = GetOrCreateDict(p, "options");
            options["apiKey"] = key;
            Json.SaveObject(configPath, cfg);

            string dbPath = OpenCodeDbPath;
            if (File.Exists(dbPath))
            {
                try
                {
                    long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    string credentialId = "cred_" + RandomId(26);
                    string valueJson = "{\"type\":\"key\",\"key\":" + Json.Quote(key) + "}";
                    string sql = "PRAGMA busy_timeout=5000;\n"
                        + "BEGIN IMMEDIATE;\n"
                        + "UPDATE credential SET active=0, time_updated=" + now + " WHERE integration_id='" + SqlEscape(spec.Id) + "' AND active=1;\n"
                        + "INSERT INTO credential (id, integration_id, label, value, connector_id, method_id, active, time_created, time_updated) VALUES ('"
                        + SqlEscape(credentialId) + "', '" + SqlEscape(spec.Id) + "', '" + SqlEscape(spec.Label) + "', '" + SqlEscape(valueJson) + "', NULL, NULL, 1, " + now + ", " + now + ");\n"
                        + "COMMIT;\n";
                    RunSqlite(sql);
                    Log("[OK] " + spec.Name + ": ключ сохранён в хранилище OpenCode (opencode.db)");
                }
                catch (Exception ex)
                {
                    Warn("Не удалось записать ключ " + spec.Name + " в opencode.db (" + ex.Message + ") — ключ записан в opencode.json; после запуска OpenChamber запустите установщик повторно.");
                }
            }
            else
            {
                Warn("Хранилище opencode.db ещё не создано — ключ " + spec.Name + " записан в opencode.json. После первого запуска OpenChamber при необходимости запустите установщик ещё раз.");
            }
        }

        private void SaveOpenAIAdminKey(string key)
        {
            string secretsDir = Path.Combine(opencodeDir, "secrets");
            string path = Path.Combine(secretsDir, "openai-admin-key");
            Directory.CreateDirectory(secretsDir);
            if (File.Exists(path)) BackupFile(path, "opencode/secrets/openai-admin-key");
            File.WriteAllText(path, key, new UTF8Encoding(false));
            if (!key.StartsWith("sk-admin-", StringComparison.OrdinalIgnoreCase))
            {
                Warn("OpenAI Admin-ключ не начинается с sk-admin- — для /v1/organization/costs нужен Admin API key; если ключ не подойдёт, расширение будет считать расход по локальной базе OpenCode.");
            }
            Log("[OK] OpenAI Admin API-ключ сохранён для учёта расхода: " + path);
        }

        private void ConnectProviders()
        {
            string adminKey = (options.OpenAIAdminKey ?? "").Trim();
            if ((options.ProviderKeys == null || options.ProviderKeys.Count == 0) && adminKey.Length == 0)
            {
                Log("[=] Шаг подключения провайдеров пропущен — «Настроить позже».");
                return;
            }
            List<string> confirmed = new List<string>();
            foreach (ProviderSpec spec in ProviderApi.All)
            {
                string key;
                if (!options.ProviderKeys.TryGetValue(spec.Id, out key)) continue;
                key = (key ?? "").Trim();
                if (key.Length == 0) continue;
                Log("Проверка API-ключа " + spec.Name + "…");
                ProviderValidationResult vr = ProviderApi.Validate(spec.Id, key, options.MockApiBase);
                if (!vr.Ok)
                {
                    result.Errors.Add("Провайдер " + spec.Name + ": " + vr.Message);
                    Log("[ОШИБКА] " + spec.Name + ": " + vr.Message);
                    continue;
                }
                Log("[OK] " + spec.Name + ": ключ подтверждён API (" + vr.Message + ")");
                try
                {
                    SaveProviderCredential(spec, key);
                    confirmed.Add(spec.Id);
                }
                catch (Exception ex)
                {
                    result.Errors.Add("Провайдер " + spec.Name + ": " + ex.Message);
                    Log("[ОШИБКА] " + spec.Name + ": " + ex.Message);
                }
            }
            if (adminKey.Length > 0)
            {
                Log("Проверка OpenAI Admin API-ключа…");
                ProviderValidationResult avr = ProviderApi.ValidateOpenAIAdmin(adminKey, options.MockApiBase);
                if (!avr.Ok)
                {
                    result.Errors.Add("OpenAI Admin API: " + avr.Message);
                    Log("[ОШИБКА] OpenAI Admin API: " + avr.Message);
                }
                else
                {
                    Log("[OK] OpenAI Admin API-ключ подтверждён API (" + avr.Message + ")");
                    try
                    {
                        SaveOpenAIAdminKey(adminKey);
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add("OpenAI Admin API: " + ex.Message);
                        Log("[ОШИБКА] OpenAI Admin API: " + ex.Message);
                    }
                }
            }
            if (confirmed.Count > 0) OptimizeModels(confirmed);
        }

        private static void SetAgentModel(Dictionary<string, object> agents, string name, string model)
        {
            object obj;
            Dictionary<string, object> agent = null;
            if (agents.TryGetValue(name, out obj)) agent = obj as Dictionary<string, object>;
            if (agent == null)
            {
                agent = new Dictionary<string, object>();
                agents[name] = agent;
            }
            agent["model"] = model;
        }

        private static Dictionary<string, object> GetPreferenceValueDict(Dictionary<string, object> fields, string key)
        {
            object fieldObj;
            if (!fields.TryGetValue(key, out fieldObj)) return new Dictionary<string, object>();
            Dictionary<string, object> field = fieldObj as Dictionary<string, object>;
            if (field == null) return new Dictionary<string, object>();
            object valueObj;
            if (!field.TryGetValue("value", out valueObj)) return new Dictionary<string, object>();
            Dictionary<string, object> value = valueObj as Dictionary<string, object>;
            return value ?? new Dictionary<string, object>();
        }

        private void UpdateModelPreferences(string mainModel, string smallModel, string fallbackModel, bool hasDeepSeek)
        {
            Directory.CreateDirectory(openchamberDir);
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            bool settingsExisted = File.Exists(settingsPath);
            Dictionary<string, object> settings = settingsExisted ? Json.ParseObject(settingsPath) : new Dictionary<string, object>();
            if (settingsExisted) BackupFile(settingsPath, "openchamber/settings.json");
            settings["defaultModel"] = mainModel;
            settings["chatsDefaultModel"] = mainModel;
            settings["lastSelectedModel"] = mainModel;
            settings["smallModelUseDefault"] = false;
            settings["smallModelOverride"] = smallModel;
            if (!string.IsNullOrEmpty(fallbackModel)) settings["fallbackModel"] = fallbackModel;
            else if (settings.ContainsKey("fallbackModel")) settings.Remove("fallbackModel");
            if (settings.ContainsKey("walkthroughModelOverride")) settings["walkthroughModelOverride"] = mainModel;
            Json.SaveObject(settingsPath, settings);

            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            bool prefsExisted = File.Exists(prefsPath);
            Dictionary<string, object> prefs = prefsExisted ? Json.ParseObject(prefsPath) : new Dictionary<string, object>();
            if (prefsExisted) BackupFile(prefsPath, "openchamber/preferences.json");
            if (!prefs.ContainsKey("version")) prefs["version"] = 1;
            Dictionary<string, object> fields = GetOrCreateDict(prefs, "fields");
            fields["defaultModel"] = MakePreferenceValue(mainModel, nowMs);
            fields["chatsDefaultModel"] = MakePreferenceValue(mainModel, nowMs);
            fields["lastSelectedModel"] = MakePreferenceValue(mainModel, nowMs);
            fields["smallModelUseDefault"] = MakePreferenceValue(false, nowMs);
            fields["smallModelOverride"] = MakePreferenceValue(smallModel, nowMs);
            if (!string.IsNullOrEmpty(fallbackModel)) fields["fallbackModel"] = MakePreferenceValue(fallbackModel, nowMs);
            else if (fields.ContainsKey("fallbackModel")) fields.Remove("fallbackModel");
            if (fields.ContainsKey("walkthroughModelOverride")) fields["walkthroughModelOverride"] = MakePreferenceValue(mainModel, nowMs);
            if (hasDeepSeek)
            {
                Dictionary<string, object> lastEfforts = GetPreferenceValueDict(fields, "lastUsedEfforts");
                lastEfforts["deepseek/deepseek-flash"] = "high";
                fields["lastUsedEfforts"] = MakePreferenceValue(lastEfforts, nowMs);
                Dictionary<string, object> recentEfforts = GetPreferenceValueDict(fields, "recentEfforts");
                recentEfforts["deepseek/deepseek-flash"] = new object[] { "high", "low", "max", "none" };
                fields["recentEfforts"] = MakePreferenceValue(recentEfforts, nowMs);
            }
            Json.SaveObject(prefsPath, prefs);
        }

        private void CleanStrataOverrides(string fallbackModel)
        {
            if (string.IsNullOrEmpty(fallbackModel) || fallbackModel.StartsWith("strata/", StringComparison.OrdinalIgnoreCase)) fallbackModel = "deepseek/deepseek-flash";
            Directory.CreateDirectory(openchamberDir);
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            if (File.Exists(settingsPath))
            {
                Dictionary<string, object> settings = Json.ParseObject(settingsPath);
                object obj;
                string cur = settings.TryGetValue("smallModelOverride", out obj) ? obj as string : null;
                if (!string.IsNullOrEmpty(cur) && cur.StartsWith("strata/", StringComparison.OrdinalIgnoreCase))
                {
                    BackupFile(settingsPath, "openchamber/settings.json");
                    settings["smallModelUseDefault"] = false;
                    settings["smallModelOverride"] = fallbackModel;
                    Json.SaveObject(settingsPath, settings);
                }
            }
            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            if (File.Exists(prefsPath))
            {
                Dictionary<string, object> prefs = Json.ParseObject(prefsPath);
                Dictionary<string, object> fields = GetOrCreateDict(prefs, "fields");
                string cur = null;
                object fieldObj;
                if (fields.TryGetValue("smallModelOverride", out fieldObj))
                {
                    Dictionary<string, object> field = fieldObj as Dictionary<string, object>;
                    if (field != null)
                    {
                        object valueObj;
                        if (field.TryGetValue("value", out valueObj)) cur = valueObj as string;
                    }
                }
                if (!string.IsNullOrEmpty(cur) && cur.StartsWith("strata/", StringComparison.OrdinalIgnoreCase))
                {
                    BackupFile(prefsPath, "openchamber/preferences.json");
                    fields["smallModelUseDefault"] = MakePreferenceValue(false, nowMs);
                    fields["smallModelOverride"] = MakePreferenceValue(fallbackModel, nowMs);
                    Json.SaveObject(prefsPath, prefs);
                }
            }
        }

        private void RemoveStrataIntegration(string fallbackModel)
        {
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            if (File.Exists(configPath))
            {
                Dictionary<string, object> cfg = Json.ParseObject(configPath);
                if (ConfigHasStrata(cfg))
                {
                    BackupFile(configPath, "opencode/opencode.json");
                    StripStrataFromConfig(cfg);
                    if (string.IsNullOrEmpty(fallbackModel) && cfg.ContainsKey("model")) fallbackModel = cfg["model"] as string;
                    Json.SaveObject(configPath, cfg);
                    Log("[OK] Конфигурация OpenCode очищена от Strata (видеокарта не найдена: провайдер strata не настраивается)");
                }
                else if (string.IsNullOrEmpty(fallbackModel) && cfg.ContainsKey("model"))
                {
                    fallbackModel = cfg["model"] as string;
                }
            }
            CleanStrataOverrides(fallbackModel);
        }

        private void UpdateSmallModelOverride(string smallModel)
        {
            Directory.CreateDirectory(openchamberDir);
            long nowMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            bool settingsExisted = File.Exists(settingsPath);
            Dictionary<string, object> settings = settingsExisted ? Json.ParseObject(settingsPath) : new Dictionary<string, object>();
            if (settingsExisted) BackupFile(settingsPath, "openchamber/settings.json");
            settings["smallModelUseDefault"] = false;
            settings["smallModelOverride"] = smallModel;
            Json.SaveObject(settingsPath, settings);

            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            bool prefsExisted = File.Exists(prefsPath);
            Dictionary<string, object> prefs = prefsExisted ? Json.ParseObject(prefsPath) : new Dictionary<string, object>();
            if (prefsExisted) BackupFile(prefsPath, "openchamber/preferences.json");
            if (!prefs.ContainsKey("version")) prefs["version"] = 1;
            Dictionary<string, object> fields = GetOrCreateDict(prefs, "fields");
            fields["smallModelUseDefault"] = MakePreferenceValue(false, nowMs);
            fields["smallModelOverride"] = MakePreferenceValue(smallModel, nowMs);
            Json.SaveObject(prefsPath, prefs);
        }

        private void WriteStrataReadme(StrataAssessment assessment, StrataRecommendation chosen, string strataRef)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Strata — локальные модели для OpenChamber");
                sb.AppendLine();
                sb.AppendLine("Анализ ПК: " + assessment.Hardware.Summary());
                sb.AppendLine();
                if (assessment.Planned != null)
                {
                    sb.AppendLine("## Рекомендация для этого ПК");
                    sb.AppendLine("- Модель: " + assessment.Planned.Title + " (`" + assessment.Planned.ModelId + "`), контекст " + assessment.Planned.ContextLabel);
                    sb.AppendLine("- Загрузка: " + assessment.Planned.DownloadText);
                    if (!string.IsNullOrEmpty(assessment.Planned.WarningText)) sb.AppendLine("- Пояснение: " + assessment.Planned.WarningText);
                    sb.AppendLine("- Запуск: `" + assessment.Planned.LaunchCommand + "`");
                    sb.AppendLine();
                }
                sb.AppendLine("## Текущая настройка OpenChamber");
                sb.AppendLine("- Провайдер: `strata` → `" + strataRef + "`");
                sb.AppendLine(chosen.Running ? "- Используется запущенный сервер: " + chosen.Url : "- Адрес по умолчанию: http://127.0.0.1:8080/v1");
                sb.AppendLine();
                if (assessment.CliPath.Length == 0)
                {
                    sb.AppendLine("## Установка Strata");
                    sb.AppendLine("```powershell");
                    sb.AppendLine("irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex");
                    sb.AppendLine("```");
                    sb.AppendLine("После установки откройте новый терминал и запустите модель командой выше (или `strata launch` в интерактивном режиме).");
                    sb.AppendLine();
                }
                sb.AppendLine("Документация: https://github.com/Niko1221/Strata");
                File.WriteAllText(Path.Combine(opencodeDir, "STRATA.md"), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Warn("Не удалось записать STRATA.md: " + ex.Message);
            }
        }

        private void OptimizeModels(List<string> newlyConfirmed)
        {
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            bool existed = File.Exists(configPath);
            Dictionary<string, object> cfg = existed ? Json.ParseObject(configPath) : new Dictionary<string, object>();
            bool strataGpu = StrataPlanner.HasStrataGpu(root);
            if (!strataGpu && ConfigHasStrata(cfg)) StripStrataFromConfig(cfg);
            bool hasDeepSeek = newlyConfirmed.Contains("deepseek", StringComparer.OrdinalIgnoreCase) || ConfigHasProviderKey(cfg, "deepseek") || ProviderConnectedInDb("deepseek");
            bool hasXai = newlyConfirmed.Contains("xai", StringComparer.OrdinalIgnoreCase) || ConfigHasProviderKey(cfg, "xai") || ProviderConnectedInDb("xai");
            bool hasOpenai = newlyConfirmed.Contains("openai", StringComparer.OrdinalIgnoreCase) || ConfigHasProviderKey(cfg, "openai") || ProviderConnectedInDb("openai");
            string strataModel = strataGpu ? GetStrataModelId(cfg) : "";
            bool hasStrata = !string.IsNullOrEmpty(strataModel);
            if (!hasDeepSeek && !hasXai && !hasOpenai)
            {
                Log("[=] Нет подтверждённых платных провайдеров — оптимизация моделей пропущена.");
                return;
            }
            string mainModel, fallbackModel = null;
            if (hasDeepSeek)
            {
                mainModel = "deepseek/deepseek-flash";
                if (hasXai) fallbackModel = "xai/grok-4.3";
                else if (hasOpenai) fallbackModel = "openai/gpt-6-luna-flex";
            }
            else if (hasOpenai)
            {
                mainModel = "openai/gpt-6-luna-flex";
                if (hasXai) fallbackModel = "xai/grok-4.3";
            }
            else
            {
                mainModel = "xai/grok-4.20-0309-non-reasoning";
                fallbackModel = null;
            }
            string strataRef = hasStrata ? "strata/" + strataModel : "";
            string smallModel = hasStrata ? strataRef : (hasOpenai ? "openai/gpt-6-luna-flex" : mainModel);

            if (existed) BackupFile(configPath, "opencode/opencode.json");
            Directory.CreateDirectory(opencodeDir);
            cfg["model"] = mainModel;
            cfg["small_model"] = smallModel;
            RemoveOllamaFromConfig(cfg);
            Dictionary<string, object> agents = GetOrCreateDict(cfg, "agents");
            string[] paidAgents = new string[] { "build", "plan", "general", "explore", "compaction", "summary", "normal", "chat", "control", "docs", "tester", "researcher", "reviewer", "architect", "security" };
            if (hasDeepSeek)
            {
                // DeepSeek V4.1 Flash 1214: размышления включаются вариантом в ссылке модели.
                Dictionary<string, string> routes = new Dictionary<string, string>
                {
                    { "build", "deepseek/deepseek-flash#high" },
                    { "plan", "deepseek/deepseek-flash#high" },
                    { "general", "deepseek/deepseek-flash#high" },
                    { "normal", "deepseek/deepseek-flash#high" },
                    { "reviewer", "deepseek/deepseek-flash#high" },
                    { "architect", "deepseek/deepseek-flash#max" },
                    { "security", "deepseek/deepseek-flash#max" }
                };
                foreach (KeyValuePair<string, string> route in routes) SetAgentModel(agents, route.Key, route.Value);
                if (!hasStrata)
                {
                    routes = new Dictionary<string, string>
                    {
                        { "chat", "deepseek/deepseek-flash#low" },
                        { "control", "deepseek/deepseek-flash#low" },
                        { "tester", "deepseek/deepseek-flash#low" },
                        { "researcher", "deepseek/deepseek-flash#low" },
                        { "explore", "deepseek/deepseek-flash#low" },
                        { "docs", "deepseek/deepseek-flash#none" },
                        { "compaction", "deepseek/deepseek-flash#none" },
                        { "summary", "deepseek/deepseek-flash#none" }
                    };
                    foreach (KeyValuePair<string, string> route in routes) SetAgentModel(agents, route.Key, route.Value);
                }
            }
            else
            {
                foreach (string name in paidAgents) SetAgentModel(agents, name, mainModel);
            }
            if (hasStrata)
            {
                foreach (string name in new string[] { "chat", "control", "tester", "researcher", "explore", "docs", "compaction", "summary" })
                {
                    if (agents.ContainsKey(name)) SetAgentModel(agents, name, strataRef);
                }
                foreach (string name in new string[] { "worker", "local", "free" })
                {
                    SetAgentModel(agents, name, strataRef);
                }
            }
            Json.SaveObject(configPath, cfg);
            UpdateModelPreferences(mainModel, smallModel, fallbackModel, hasDeepSeek);
            Log("[OK] Оптимизация расхода: основная модель " + (hasDeepSeek ? "deepseek/deepseek-flash (high)" : mainModel) + "; мелкие задачи " + smallModel
                + (hasDeepSeek ? "; ревью high, архитектура/безопасность max" : "")
                + (fallbackModel != null ? "; резерв " + fallbackModel : "; резерв не задан")
                + (hasStrata ? "; локальный ИИ Strata: " + strataModel : "; локальный ИИ Strata не настроен"));
        }

        private void InstallStrata()
        {
            StrataAssessment assessment = StrataPlanner.Assess(root);
            StrataHardware hw = assessment.Hardware;
            Log("Анализ ПК для Strata: " + hw.Summary());
            if (!assessment.HasGpu)
            {
                Log("[=] Видеокарта не найдена (или не поддерживается Strata) — интеграция Strata пропущена: провайдер strata не настраивается, так как Strata работает только с видеокартой.");
                RemoveStrataIntegration(null);
                return;
            }
            if (assessment.CliPath.Length > 0)
            {
                Log("Strata Terminal найден: " + assessment.CliPath);
            }
            else
            {
                Log("[=] Strata Terminal не найден — рекомендация рассчитана по комплектующим ПК.");
                Log("    Установка Strata (PowerShell): irm -TimeoutSec 120 https://github.com/Niko1221/Strata/releases/latest/download/install.ps1 | iex");
            }
            if (assessment.Planned != null)
            {
                Log("Рекомендация Strata для этого ПК: " + assessment.Planned.Title + " (" + assessment.Planned.ModelId + "), контекст " + assessment.Planned.ContextLabel + "; " + assessment.Planned.DownloadText);
                if (!string.IsNullOrEmpty(assessment.Planned.WarningText)) Log("    " + assessment.Planned.WarningText);
                Log("    Запуск: " + assessment.Planned.LaunchCommand);
            }
            StrataRecommendation chosen = assessment.Chosen;
            if (chosen == null) throw new InvalidOperationException("Не удалось определить модель Strata для этого ПК");
            if (chosen.Running)
            {
                Log("Найден запущенный сервер Strata: " + chosen.Title + " (" + chosen.ModelId + ") — " + chosen.Url + "; используется его конфигурация.");
                if (!string.IsNullOrEmpty(chosen.WarningText)) Log("    " + chosen.WarningText);
            }
            else
            {
                Log("Будет настроена локальная модель Strata: " + chosen.Title + " (" + chosen.ModelId + "), контекст " + chosen.ContextLabel + ", провайдер strata, URL http://127.0.0.1:8080/v1");
            }
            string strataRef = "strata/" + chosen.ModelId;
            string configPath = Path.Combine(opencodeDir, "opencode.json");
            bool existed = File.Exists(configPath);
            Dictionary<string, object> cfg = existed ? Json.ParseObject(configPath) : new Dictionary<string, object>();
            if (existed) BackupFile(configPath, "opencode/opencode.json");
            Dictionary<string, object> providers = GetOrCreateDict(cfg, "providers");
            Dictionary<string, object> providerCfg = chosen.ProviderConfig != null ? chosen.ProviderConfig : StrataPlanner.BuildProviderConfig(chosen.ModelId, chosen.Title, chosen.Context, chosen.Vision);
            providers["strata"] = Json.Clone(providerCfg);
            RemoveOllamaFromConfig(cfg);
            cfg["small_model"] = strataRef;
            Dictionary<string, object> agents = GetOrCreateDict(cfg, "agents");
            foreach (string name in new string[] { "chat", "control", "tester", "researcher", "explore", "docs", "compaction", "summary" })
            {
                if (agents.ContainsKey(name)) SetAgentModel(agents, name, strataRef);
            }
            foreach (string name in new string[] { "worker", "local", "free" })
            {
                SetAgentModel(agents, name, strataRef);
            }
            Json.SaveObject(configPath, cfg);
            UpdateSmallModelOverride(strataRef);
            WriteStrataReadme(assessment, chosen, strataRef);
            Log("[OK] Локальный ИИ Strata настроен: " + strataRef + " (провайдер providers.strata, агенты worker/local/free и мелкие задачи); small_model = " + strataRef);
            if (!chosen.Running)
            {
                Log("    После установки Strata запустите рекомендованную модель: " + chosen.LaunchCommand);
                Log("    Проверка сервера: strata launch --status; подключение OpenCode: strata connect opencode --check");
            }
        }

        private static Dictionary<string, object> TryParseObject(string path)
        {
            try { return File.Exists(path) ? Json.ParseObject(path) : null; }
            catch { return null; }
        }

        private static List<object> GetListValue(Dictionary<string, object> obj, string key)
        {
            if (obj == null) return null;
            object value;
            if (!obj.TryGetValue(key, out value) || !IsListValue(value)) return null;
            return AsList(value);
        }

        private void LogSetupDiagnostics()
        {
            List<string> problems = new List<string>();
            string[] extIds = new string[] { "openai-usage", "xai-usage" };
            bool extensionsSelected = options.Components.Contains("extensions");
            if (extensionsSelected)
            {
                foreach (string id in extIds)
                {
                    string entry = Path.Combine(openchamberDir, "extensions", id, "service", "main.js");
                    if (!File.Exists(entry)) problems.Add("нет файла расширения " + id + " (" + entry + ")");
                }
            }

            string registryPath = Path.Combine(openchamberDir, "extensions.json");
            Dictionary<string, object> registry = TryParseObject(registryPath);
            if (registry == null && extensionsSelected) problems.Add("extensions.json отсутствует или повреждён");
            if (registry != null)
            {
                List<object> paths = GetListValue(registry, "paths");
                if (paths != null)
                {
                    foreach (string id in extIds)
                    {
                        bool found = false;
                        foreach (object p in paths)
                        {
                            string s = p as string;
                            if (s != null && LeafName(s).Equals(id, StringComparison.OrdinalIgnoreCase)) { found = true; break; }
                        }
                        if (!found) problems.Add("в extensions.json paths нет " + id);
                    }
                }
                else problems.Add("в extensions.json нет массива paths");

                object grantsObj;
                Dictionary<string, object> grants = null;
                if (registry.TryGetValue("capabilityGrants", out grantsObj)) grants = grantsObj as Dictionary<string, object>;
                foreach (string id in extIds)
                {
                    object gObj;
                    List<object> g = null;
                    if (grants != null && grants.TryGetValue(id, out gObj)) g = AsList(gObj);
                    bool hasService = false;
                    if (g != null) foreach (object item in g) if (string.Equals(item as string, "service", StringComparison.OrdinalIgnoreCase)) { hasService = true; break; }
                    if (!hasService) problems.Add("в extensions.json у " + id + " нет права service");
                }

                object disabledObj;
                Dictionary<string, object> disabled = null;
                if (registry.TryGetValue("disabledGuests", out disabledObj)) disabled = disabledObj as Dictionary<string, object>;
                if (disabled != null)
                {
                    foreach (string id in extIds)
                    {
                        object v;
                        if (disabled.TryGetValue(id, out v) && v is bool && (bool)v) problems.Add(id + " отключено в disabledGuests");
                    }
                }
            }

            string settingsPath = Path.Combine(openchamberDir, "settings.json");
            Dictionary<string, object> settings = TryParseObject(settingsPath);
            List<object> settingsList = GetListValue(settings, "usageDropdownProviders");
            if (settingsList == null) problems.Add("в settings.json нет списка usageDropdownProviders");
            else foreach (string id in new string[] { "ext-openai-usage", "ext-xai-usage" }) if (!ListHasString(settingsList, id)) problems.Add("в settings.json usageDropdownProviders нет " + id);

            string prefsPath = Path.Combine(openchamberDir, "preferences.json");
            Dictionary<string, object> prefs = TryParseObject(prefsPath);
            List<object> prefsList = null;
            if (prefs != null)
            {
                object fieldsObj;
                Dictionary<string, object> fields = null;
                if (prefs.TryGetValue("fields", out fieldsObj)) fields = fieldsObj as Dictionary<string, object>;
                if (fields != null)
                {
                    object fieldObj;
                    Dictionary<string, object> field = null;
                    if (fields.TryGetValue("usageDropdownProviders", out fieldObj)) field = fieldObj as Dictionary<string, object>;
                    if (field != null)
                    {
                        object valObj;
                        if (field.TryGetValue("value", out valObj) && IsListValue(valObj)) prefsList = AsList(valObj);
                    }
                }
            }
            if (prefsList == null) problems.Add("в preferences.json нет поля usageDropdownProviders.value");
            else foreach (string id in new string[] { "ext-openai-usage", "ext-xai-usage" }) if (!ListHasString(prefsList, id)) problems.Add("в preferences.json usageDropdownProviders нет " + id);

            if (problems.Count > 0)
            {
                Warn("Проверка установки: " + string.Join("; ", problems.ToArray()));
            }
            else
            {
                Log("[OK] Проверка установки: OpenAI · расход и xAI · баланс зарегистрированы, включены и выбраны в разделе «Использование».");
            }
        }

        private static bool ListHasString(List<object> list, string value)
        {
            foreach (object item in list)
            {
                string s = item as string;
                if (s != null && string.Equals(s, value, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void CopyInstalledReadme()
        {
            string src = Path.Combine(payloadDir, "README-AGENT-SETUP.md");
            if (!File.Exists(src)) return;
            Directory.CreateDirectory(openchamberDir);
            File.Copy(src, Path.Combine(openchamberDir, "AGENT-SETUP-README.md"), true);
        }
    }

    public class InstallerForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(250, 249, 245);
        private static readonly Color Ink = Color.FromArgb(31, 30, 27);
        private static readonly Color Muted = Color.FromArgb(107, 103, 95);
        private static readonly Color Accent = Color.FromArgb(217, 119, 87);
        private static readonly Color Cream = Color.FromArgb(240, 238, 230);
        private static readonly Color Border = Color.FromArgb(226, 222, 212);
        private static readonly Color OkColor = Color.FromArgb(63, 125, 90);
        private static readonly Color WarnColor = Color.FromArgb(180, 85, 63);

        private readonly InstallOptions cli;
        private readonly Dictionary<string, CheckBox> checks = new Dictionary<string, CheckBox>();
        private TextBox appPathBox;
        private Label appStatusLabel;
        private Label strataInfoLabel;
        private ProgressBar progressBar;
        private Label statusLabel;
        private TextBox logBox;
        private Button installButton;
        private Button closeButton;
        private Button browseButton;
        private bool installing;
        private bool finished;

        public InstallerForm(InstallOptions opts)
        {
            cli = opts;
            InitializeComponent();
            string detected = cli.AppPath;
            if (string.IsNullOrEmpty(detected)) detected = InstallerEngine.DetectAppBase(RootDir);
            appPathBox.Text = detected ?? "";
            UpdateAppStatus();
            UpdateStrataInfo();
        }

        private void UpdateStrataInfo()
        {
            if (strataInfoLabel == null) return;
            try
            {
                StrataAssessment a = StrataPlanner.Assess(RootDir);
                StrataHardware hw = a.Hardware;
                CheckBox cb;
                bool hasCb = checks.TryGetValue("strata", out cb);
                string baseText = "Анализ ПК: ОЗУ " + hw.RamGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ, GPU: " + hw.GpuSummary()
                    + ", свободно на " + hw.SystemDrive + " " + hw.SystemDriveFreeGb.ToString("0.#", CultureInfo.InvariantCulture) + " ГБ";
                if (!a.HasGpu)
                {
                    if (hasCb)
                    {
                        cb.Enabled = false;
                        cb.Checked = false;
                        cb.ForeColor = Muted;
                        cb.Text = "Локальные модели Strata — недоступно: видеокарта не найдена (провайдер strata не интегрируется)";
                    }
                    strataInfoLabel.Text = baseText + Environment.NewLine + "Видеокарта не найдена — интеграция Strata не выполняется: провайдер strata работает только с видеокартой.";
                    strataInfoLabel.ForeColor = WarnColor;
                    return;
                }
                if (hasCb)
                {
                    cb.Enabled = true;
                    cb.Checked = true;
                    cb.ForeColor = Ink;
                    cb.Text = "Локальные модели Strata — анализ ПК, рекомендация модели и настройка провайдера strata";
                }
                string text = baseText;
                if (a.Planned != null)
                {
                    text += Environment.NewLine + "Рекомендация Strata: " + a.Planned.Title + " (" + a.Planned.ContextLabel + ")";
                    if (a.Planned.Source == "pc-analysis" && !string.IsNullOrEmpty(a.Planned.WarningText)) text += " — " + a.Planned.WarningText;
                    if (a.Running != null) text += "; сейчас запущена: " + a.Running.Title + " (" + a.Running.ModelId + ")";
                }
                if (a.CliPath.Length == 0) text += Environment.NewLine + "Strata Terminal не найден — установите с github.com/Niko1221/Strata; рекомендация рассчитана по ПК.";
                strataInfoLabel.Text = text;
                strataInfoLabel.ForeColor = OkColor;
            }
            catch (Exception ex)
            {
                strataInfoLabel.Text = "Strata: не удалось выполнить анализ ПК (" + ex.Message + ")";
                strataInfoLabel.ForeColor = WarnColor;
            }
        }

        private string RootDir
        {
            get { return string.IsNullOrEmpty(cli.Root) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : cli.Root; }
        }

        private void InitializeComponent()
        {
            Text = "Установщик доработок агента OpenChamber";
            ClientSize = new Size(840, 860);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Bg;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.Font;

            Panel header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(840, 96);
            header.BackColor = Ink;
            Controls.Add(header);

            Label title = new Label();
            title.AutoSize = true;
            title.Text = "Доработки агента OpenChamber";
            title.Font = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Cream;
            title.Location = new Point(26, 16);
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.AutoSize = true;
            subtitle.Text = "Установщик для Windows 10/11 · конфигурация, навыки, темы, расширения, CUA, русификация и локальные модели Strata";
            subtitle.Font = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(201, 195, 181);
            subtitle.Location = new Point(28, 56);
            header.Controls.Add(subtitle);

            Label badge = new Label();
            badge.Text = "v1.2.19";
            badge.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold, GraphicsUnit.Point);
            badge.BackColor = Accent;
            badge.ForeColor = Color.White;
            badge.TextAlign = ContentAlignment.MiddleCenter;
            badge.Size = new Size(68, 24);
            badge.Location = new Point(744, 22);
            header.Controls.Add(badge);

            Label compTitle = new Label();
            compTitle.AutoSize = true;
            compTitle.Text = "Компоненты";
            compTitle.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
            compTitle.ForeColor = Ink;
            compTitle.Location = new Point(26, 112);
            Controls.Add(compTitle);

            Button selAll = MakeLinkButton("Все", new Point(692, 108));
            selAll.Click += delegate { SetAllChecked(true); };
            Controls.Add(selAll);
            Button selNone = MakeLinkButton("Снять", new Point(744, 108));
            selNone.Click += delegate { SetAllChecked(false); };
            Controls.Add(selNone);

            string[,] items = new string[,]
            {
                { "config", "Конфигурация агента — AGENTS.md, команды, стили ответа, плагин режимов, скрипты" },
                { "skills", "Навыки и Claude-режим — каталог навыков, skills-admin, .claude и .agents" },
                { "themes", "Темы Claude Dark / Light — установка тем и выбор в настройках OpenChamber" },
                { "extensions", "Расширения OpenChamber — файловая панель, расход DeepSeek / OpenAI / xAI, GPU-монитор" },
                { "cua", "CUA Driver — установка драйвера и подключение MCP cua-driver к агенту" },
                { "ru", "Русская локализация — комплект русификатора и патч установленной OpenChamber" },
                { "strata", "Локальные модели Strata — анализ ПК, рекомендация модели и настройка провайдера strata" }
            };
            int y = 136;
            for (int i = 0; i < items.GetLength(0); i++)
            {
                CheckBox cb = new CheckBox();
                cb.Text = items[i, 1];
                cb.Tag = items[i, 0];
                cb.Checked = true;
                cb.AutoSize = false;
                cb.Size = new Size(790, 28);
                cb.Location = new Point(26, y);
                cb.BackColor = Bg;
                cb.ForeColor = Ink;
                cb.FlatStyle = FlatStyle.System;
                checks[items[i, 0]] = cb;
                Controls.Add(cb);
                y += 34;
            }

            Label appLabel = new Label();
            appLabel.AutoSize = true;
            appLabel.Text = "Папка OpenChamber (для русской локализации):";
            appLabel.Font = new Font("Segoe UI", 9.25f, FontStyle.Bold, GraphicsUnit.Point);
            appLabel.ForeColor = Ink;
            appLabel.Location = new Point(26, 382);
            Controls.Add(appLabel);

            appPathBox = new TextBox();
            appPathBox.Location = new Point(26, 406);
            appPathBox.Size = new Size(688, 27);
            appPathBox.BackColor = Color.White;
            appPathBox.ForeColor = Ink;
            appPathBox.BorderStyle = BorderStyle.FixedSingle;
            appPathBox.TextChanged += delegate { UpdateAppStatus(); };
            Controls.Add(appPathBox);

            browseButton = new Button();
            browseButton.Text = "Обзор…";
            browseButton.Location = new Point(724, 405);
            browseButton.Size = new Size(90, 28);
            browseButton.FlatStyle = FlatStyle.Flat;
            browseButton.FlatAppearance.BorderColor = Border;
            browseButton.BackColor = Color.White;
            browseButton.ForeColor = Ink;
            browseButton.Click += delegate
            {
                using (FolderBrowserDialog dlg = new FolderBrowserDialog())
                {
                    dlg.Description = "Выберите папку установленной OpenChamber (например, @openchamberelectron)";
                    dlg.ShowNewFolderButton = false;
                    if (Directory.Exists(appPathBox.Text)) dlg.SelectedPath = appPathBox.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK) appPathBox.Text = dlg.SelectedPath;
                }
            };
            Controls.Add(browseButton);

            appStatusLabel = new Label();
            appStatusLabel.AutoSize = false;
            appStatusLabel.Location = new Point(26, 438);
            appStatusLabel.Size = new Size(790, 22);
            appStatusLabel.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            appStatusLabel.ForeColor = Muted;
            Controls.Add(appStatusLabel);

            strataInfoLabel = new Label();
            strataInfoLabel.AutoSize = false;
            strataInfoLabel.Location = new Point(26, 462);
            strataInfoLabel.Size = new Size(790, 46);
            strataInfoLabel.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            strataInfoLabel.ForeColor = OkColor;
            strataInfoLabel.Text = "Анализ ПК для Strata…";
            Controls.Add(strataInfoLabel);

            Label note = new Label();
            note.AutoSize = false;
            note.Location = new Point(26, 512);
            note.Size = new Size(790, 32);
            note.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Muted;
            note.Text = "API-ключи вводятся на следующем шаге (или «Настроить позже»). История чатов и веса моделей в установщик не входят. Существующие ключи и настройки сохраняются. Перед установкой закройте OpenChamber.";
            Controls.Add(note);

            progressBar = new ProgressBar();
            progressBar.Location = new Point(26, 550);
            progressBar.Size = new Size(790, 14);
            progressBar.Minimum = 0;
            progressBar.Maximum = 100;
            progressBar.Style = ProgressBarStyle.Continuous;
            Controls.Add(progressBar);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(26, 570);
            statusLabel.Size = new Size(790, 22);
            statusLabel.Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Ink;
            statusLabel.Text = "Готов к установке";
            Controls.Add(statusLabel);

            logBox = new TextBox();
            logBox.Location = new Point(26, 600);
            logBox.Size = new Size(790, 174);
            logBox.Multiline = true;
            logBox.ReadOnly = true;
            logBox.ScrollBars = ScrollBars.Vertical;
            logBox.BackColor = Color.FromArgb(245, 243, 238);
            logBox.ForeColor = Ink;
            logBox.BorderStyle = BorderStyle.FixedSingle;
            logBox.Font = new Font("Consolas", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
            Controls.Add(logBox);

            installButton = new Button();
            installButton.Text = "Установить";
            installButton.Location = new Point(640, 790);
            installButton.Size = new Size(176, 38);
            installButton.FlatStyle = FlatStyle.Flat;
            installButton.FlatAppearance.BorderSize = 0;
            installButton.BackColor = Accent;
            installButton.ForeColor = Color.White;
            installButton.Font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Point);
            installButton.Click += OnInstallClick;
            Controls.Add(installButton);

            closeButton = new Button();
            closeButton.Text = "Закрыть";
            closeButton.Location = new Point(534, 790);
            closeButton.Size = new Size(94, 38);
            closeButton.FlatStyle = FlatStyle.Flat;
            closeButton.FlatAppearance.BorderColor = Border;
            closeButton.BackColor = Color.White;
            closeButton.ForeColor = Ink;
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (installing) e.Cancel = true;
            };
        }

        private Button MakeLinkButton(string text, Point location)
        {
            Button b = new Button();
            b.Text = text;
            b.Location = location;
            b.Size = new Size(46, 24);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Bg;
            b.BackColor = Bg;
            b.ForeColor = Accent;
            b.Font = new Font("Segoe UI", 9f, FontStyle.Underline, GraphicsUnit.Point);
            b.TabStop = false;
            return b;
        }

        private void SetAllChecked(bool value)
        {
            foreach (CheckBox cb in checks.Values)
            {
                if (cb.Enabled) cb.Checked = value;
            }
        }

        private void UpdateAppStatus()
        {
            string assets = InstallerEngine.FindAssets(appPathBox.Text.Trim(), RootDir);
            if (assets != null)
            {
                appStatusLabel.Text = "Найдена OpenChamber: " + assets;
                appStatusLabel.ForeColor = OkColor;
            }
            else
            {
                appStatusLabel.Text = "OpenChamber не найдена — укажите папку вручную; патч локализации будет пропущен.";
                appStatusLabel.ForeColor = WarnColor;
            }
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            logBox.AppendText(text + Environment.NewLine);
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        private void ApplyProgress(int percent, string message)
        {
            if (percent >= 0)
            {
                if (percent > 100) percent = 100;
                if (percent < 0) percent = 0;
                progressBar.Value = percent;
            }
            if (!string.IsNullOrEmpty(message))
            {
                AppendLog(message);
                if (percent >= 0 && percent < 100) statusLabel.Text = message;
            }
        }

        private void OnProgress(int percent, string message)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke((Action)delegate { ApplyProgress(percent, message); });
                else ApplyProgress(percent, message);
            }
            catch { }
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            if (finished && !installing)
            {
                Close();
                return;
            }
            if (installing) return;

            InstallOptions opts = new InstallOptions();
            opts.Root = RootDir;
            opts.AppPath = appPathBox.Text.Trim();
            opts.Silent = false;
            foreach (KeyValuePair<string, CheckBox> pair in checks)
            {
                if (pair.Value.Checked && pair.Value.Enabled) opts.Components.Add(pair.Key);
            }
            if (opts.Components.Count == 0)
            {
                MessageBox.Show(this, "Выберите хотя бы один компонент.", "OpenChamber Agent Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            bool ruSelected = opts.Components.Contains("ru");
            if (ruSelected && InstallerEngine.FindAssets(opts.AppPath, opts.Root) == null)
            {
                DialogResult answer = MessageBox.Show(this,
                    "OpenChamber не найдена в указанной папке. Патч русской локализации не будет применён (файлы русификатора скопируются).\n\nПродолжить установку?",
                    "OpenChamber Agent Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
            }
            while (InstallerEngine.IsOpenChamberRunning())
            {
                DialogResult closeAnswer = MessageBox.Show(this,
                    "OpenChamber сейчас запущена.\n\nЧтобы расширения «OpenAI · расход» и «xAI · баланс» и список провайдеров применились, полностью закройте OpenChamber (окно, значок в трее и фоновый OpenChamber Server) и нажмите «Повторить».\n\nЕсли OpenChamber останется запущенной, она может перезаписать новые настройки старыми при выходе.",
                    "OpenChamber Agent Setup", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
                if (closeAnswer != DialogResult.Retry) return;
            }
            opts.MockApiBase = cli.MockApiBase;
            opts.SkipApi = cli.SkipApi;
            if (!opts.SkipApi)
            {
                using (ProviderSetupForm providerForm = new ProviderSetupForm(opts))
                {
                    if (providerForm.ShowDialog(this) != DialogResult.OK) return;
                    opts.ProviderKeys = providerForm.ResultKeys;
                    opts.OpenAIAdminKey = providerForm.ResultAdminKey;
                }
            }

            installing = true;
            finished = false;
            SetControlsEnabled(false);
            logBox.Clear();
            progressBar.Value = 0;
            statusLabel.Text = "Установка…";
            statusLabel.ForeColor = Ink;
            installButton.Text = "Установка…";

            Thread worker = new Thread(delegate()
            {
                InstallResult result = null;
                Exception fatal = null;
                try
                {
                    InstallerEngine engine = new InstallerEngine(opts, OnProgress);
                    result = engine.Run();
                }
                catch (Exception ex)
                {
                    fatal = ex;
                }
                try
                {
                    if (!IsDisposed) BeginInvoke((Action)delegate { FinishInstall(result, fatal); });
                }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void SetControlsEnabled(bool enabled)
        {
            foreach (CheckBox cb in checks.Values) cb.Enabled = enabled;
            appPathBox.Enabled = enabled;
            browseButton.Enabled = enabled;
            installButton.Enabled = enabled;
            closeButton.Enabled = enabled;
        }

        private void FinishInstall(InstallResult result, Exception fatal)
        {
            installing = false;
            SetControlsEnabled(true);
            installButton.Enabled = true;
            installButton.Text = "Готово";
            finished = true;

            if (fatal != null)
            {
                statusLabel.Text = "Ошибка установки";
                statusLabel.ForeColor = WarnColor;
                AppendLog("КРИТИЧЕСКАЯ ОШИБКА: " + fatal.Message);
                MessageBox.Show(this, "Установка прервана:\n" + fatal.Message, "OpenChamber Agent Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            try
            {
                string logDir = Path.Combine(RootDir, ".config", "openchamber");
                Directory.CreateDirectory(logDir);
                File.WriteAllText(Path.Combine(logDir, "agent-installer-last.log"), logBox.Text, new UTF8Encoding(false));
            }
            catch { }
            if (result.Errors.Count > 0)
            {
                statusLabel.Text = "Завершено с ошибками — подробности в журнале";
                statusLabel.ForeColor = WarnColor;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Установка завершена с ошибками:");
                foreach (string err in result.Errors) sb.AppendLine("• " + err);
                MessageBox.Show(this, sb.ToString(), "OpenChamber Agent Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else if (result.Warnings.Count > 0)
            {
                statusLabel.Text = "Готово с предупреждениями — подробности в журнале";
                statusLabel.ForeColor = WarnColor;
                MessageBox.Show(this, "Установка завершена. Предупреждений: " + result.Warnings.Count + ".\nПодробности — в журнале установки.", "OpenChamber Agent Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                statusLabel.Text = "Установка завершена успешно";
                statusLabel.ForeColor = OkColor;
                MessageBox.Show(this, "Все выбранные доработки установлены.\nПерезапустите OpenChamber, чтобы изменения вступили в силу.", "OpenChamber Agent Setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
    }

    public class ProviderSetupForm : Form
    {
        private static readonly Color Bg = Color.FromArgb(250, 249, 245);
        private static readonly Color Ink = Color.FromArgb(31, 30, 27);
        private static readonly Color Muted = Color.FromArgb(107, 103, 95);
        private static readonly Color Accent = Color.FromArgb(217, 119, 87);
        private static readonly Color Cream = Color.FromArgb(240, 238, 230);
        private static readonly Color Border = Color.FromArgb(226, 222, 212);
        private static readonly Color OkColor = Color.FromArgb(63, 125, 90);
        private static readonly Color WarnColor = Color.FromArgb(180, 85, 63);

        private class ProviderRow
        {
            public ProviderSpec Spec;
            public TextBox Box;
            public Button CheckButton;
            public Label Status;
            public string VerifiedKey;
            public int Generation;
        }

        private readonly InstallOptions options;
        private readonly List<ProviderRow> rows = new List<ProviderRow>();
        private CheckBox showKeys;
        private Button connectButton;
        private Button laterButton;
        private TextBox adminBox;
        private Label adminStatus;
        private Button adminCheckButton;
        private string adminVerifiedKey;
        private int adminGeneration;
        public Dictionary<string, string> ResultKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string ResultAdminKey = "";

        public ProviderSetupForm(InstallOptions opts)
        {
            options = opts;
            BuildUi();
        }

        private void BuildUi()
        {
            Text = "Подключение провайдеров по API";
            ClientSize = new Size(840, 690);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Bg;
            ForeColor = Ink;
            Font = new Font("Segoe UI", 9.25f, FontStyle.Regular, GraphicsUnit.Point);

            Panel header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(840, 76);
            header.BackColor = Ink;
            Controls.Add(header);

            Label title = new Label();
            title.AutoSize = true;
            title.Text = "Подключение провайдеров по API";
            title.Font = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Cream;
            title.Location = new Point(24, 12);
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.AutoSize = true;
            subtitle.Text = "Ключи проверяются запросом к API и сохраняются только на этом ПК";
            subtitle.Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(201, 195, 181);
            subtitle.Location = new Point(26, 45);
            header.Controls.Add(subtitle);

            Label info = new Label();
            info.AutoSize = false;
            info.Location = new Point(26, 88);
            info.Size = new Size(790, 46);
            info.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            info.ForeColor = Muted;
            info.Text = "Введите API-ключи. Пустые поля пропускаются, уже подключённые провайдеры можно оставить пустыми. Ключ сразу проверяется запросом к API, а после подключения применяется оптимизация для минимального расхода средств. OpenAI Admin-ключ ниже нужен только для показа расхода по данным кабинета и необязателен.";
            Controls.Add(info);

            int y = 138;
            foreach (ProviderSpec spec in ProviderApi.All)
            {
                rows.Add(BuildRow(spec, y));
                y += 88;
            }

            Label adminLabel = new Label();
            adminLabel.AutoSize = true;
            adminLabel.Text = "OpenAI Admin API-ключ (необязательно) — для учёта расхода OpenAI";
            adminLabel.Font = new Font("Segoe UI", 9.25f, FontStyle.Bold, GraphicsUnit.Point);
            adminLabel.ForeColor = Ink;
            adminLabel.Location = new Point(26, 404);
            Controls.Add(adminLabel);

            Label adminHint = new Label();
            adminHint.AutoSize = true;
            adminHint.Text = "— sk-admin-… · право api.usage.read · хранится в ~/.config/opencode/secrets/openai-admin-key";
            adminHint.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
            adminHint.ForeColor = Muted;
            adminHint.Location = new Point(26, 426);
            Controls.Add(adminHint);

            adminBox = new TextBox();
            adminBox.Location = new Point(26, 448);
            adminBox.Size = new Size(440, 27);
            adminBox.BackColor = Color.White;
            adminBox.ForeColor = Ink;
            adminBox.BorderStyle = BorderStyle.FixedSingle;
            adminBox.UseSystemPasswordChar = true;
            Controls.Add(adminBox);

            adminCheckButton = new Button();
            adminCheckButton.Text = "Проверить";
            adminCheckButton.Location = new Point(476, 447);
            adminCheckButton.Size = new Size(94, 28);
            adminCheckButton.FlatStyle = FlatStyle.Flat;
            adminCheckButton.FlatAppearance.BorderColor = Border;
            adminCheckButton.BackColor = Color.White;
            adminCheckButton.ForeColor = Ink;
            adminCheckButton.Click += delegate { StartAdminVerify(); };
            Controls.Add(adminCheckButton);

            adminStatus = new Label();
            adminStatus.AutoSize = false;
            adminStatus.Location = new Point(26, 479);
            adminStatus.Size = new Size(790, 20);
            adminStatus.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
            adminStatus.ForeColor = Muted;
            adminStatus.Text = "Не указан — расход OpenChamber будет считаться по локальной базе OpenCode";
            Controls.Add(adminStatus);
            adminBox.TextChanged += delegate
            {
                adminGeneration++;
                adminVerifiedKey = null;
                adminCheckButton.Enabled = true;
                adminStatus.ForeColor = Muted;
                adminStatus.Text = adminBox.Text.Trim().Length == 0
                    ? "Не указан — расход OpenChamber будет считаться по локальной базе OpenCode"
                    : "Нажмите «Проверить» для проверки Admin API-ключа";
            };
            adminBox.Leave += delegate
            {
                string key = adminBox.Text.Trim();
                if (key.Length > 0 && adminVerifiedKey != key) StartAdminVerify();
            };

            showKeys = new CheckBox();
            showKeys.Text = "Показать введённые ключи";
            showKeys.AutoSize = true;
            showKeys.Location = new Point(26, 510);
            showKeys.BackColor = Bg;
            showKeys.ForeColor = Ink;
            showKeys.FlatStyle = FlatStyle.System;
            showKeys.CheckedChanged += delegate
            {
                foreach (ProviderRow row in rows) row.Box.UseSystemPasswordChar = !showKeys.Checked;
                adminBox.UseSystemPasswordChar = !showKeys.Checked;
            };
            Controls.Add(showKeys);

            Label optNote = new Label();
            optNote.AutoSize = false;
            optNote.Location = new Point(26, 538);
            optNote.Size = new Size(790, 64);
            optNote.Font = new Font("Segoe UI", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            optNote.ForeColor = Muted;
            optNote.Text = "Оптимизация после подключения: DeepSeek Flash 1214 — основная работа (build/plan/general/normal/reviewer — high, architect/security — max); DeepSeek Pro по умолчанию не используется; xAI Grok — резерв; если подключён только OpenAI — gpt-6-luna-flex. Мелкие задачи и локальные агенты (worker/local/free, chat/control/docs/tester и др.) — локальная модель Strata (провайдер strata), подобранная по анализу ПК; без Strata — самый дешёвый из подключённых провайдеров.";
            Controls.Add(optNote);

            laterButton = new Button();
            laterButton.Text = "Настроить позже";
            laterButton.Location = new Point(472, 622);
            laterButton.Size = new Size(142, 38);
            laterButton.FlatStyle = FlatStyle.Flat;
            laterButton.FlatAppearance.BorderColor = Border;
            laterButton.BackColor = Color.White;
            laterButton.ForeColor = Ink;
            laterButton.Click += delegate
            {
                ResultKeys.Clear();
                ResultAdminKey = "";
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(laterButton);

            connectButton = new Button();
            connectButton.Text = "Подключить и установить";
            connectButton.Location = new Point(624, 622);
            connectButton.Size = new Size(192, 38);
            connectButton.FlatStyle = FlatStyle.Flat;
            connectButton.FlatAppearance.BorderSize = 0;
            connectButton.BackColor = Accent;
            connectButton.ForeColor = Color.White;
            connectButton.Font = new Font("Segoe UI", 9.75f, FontStyle.Bold, GraphicsUnit.Point);
            connectButton.Click += OnConnectClick;
            Controls.Add(connectButton);
        }

        private ProviderRow BuildRow(ProviderSpec spec, int y)
        {
            ProviderRow row = new ProviderRow();
            row.Spec = spec;

            Label name = new Label();
            name.AutoSize = true;
            name.Text = spec.Name + " API-ключ";
            name.Font = new Font("Segoe UI", 9.25f, FontStyle.Bold, GraphicsUnit.Point);
            name.ForeColor = Ink;
            name.Location = new Point(26, y);
            Controls.Add(name);

            Label hint = new Label();
            hint.AutoSize = true;
            hint.Text = "— " + spec.Hint;
            hint.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
            hint.ForeColor = Muted;
            hint.Location = new Point(150, y + 1);
            Controls.Add(hint);

            row.Box = new TextBox();
            row.Box.Location = new Point(26, y + 24);
            row.Box.Size = new Size(440, 27);
            row.Box.BackColor = Color.White;
            row.Box.ForeColor = Ink;
            row.Box.BorderStyle = BorderStyle.FixedSingle;
            row.Box.UseSystemPasswordChar = true;
            Controls.Add(row.Box);

            row.CheckButton = new Button();
            row.CheckButton.Text = "Проверить";
            row.CheckButton.Location = new Point(476, y + 23);
            row.CheckButton.Size = new Size(94, 28);
            row.CheckButton.FlatStyle = FlatStyle.Flat;
            row.CheckButton.FlatAppearance.BorderColor = Border;
            row.CheckButton.BackColor = Color.White;
            row.CheckButton.ForeColor = Ink;
            Controls.Add(row.CheckButton);

            row.Status = new Label();
            row.Status.AutoSize = false;
            row.Status.Location = new Point(26, y + 55);
            row.Status.Size = new Size(790, 20);
            row.Status.Font = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
            row.Status.ForeColor = Muted;
            row.Status.Text = "Не указан — можно пропустить или настроить позже";
            Controls.Add(row.Status);

            row.Box.TextChanged += delegate
            {
                row.Generation++;
                row.VerifiedKey = null;
                row.Status.ForeColor = Muted;
                row.Status.Text = row.Box.Text.Trim().Length == 0
                    ? "Не указан — можно пропустить или настроить позже"
                    : "Нажмите «Проверить» или перейдите к следующему полю";
            };
            row.Box.Leave += delegate
            {
                string key = row.Box.Text.Trim();
                if (key.Length > 0 && row.VerifiedKey != key) StartVerify(row);
            };
            row.CheckButton.Click += delegate { StartVerify(row); };
            return row;
        }

        private void StartVerify(ProviderRow row)
        {
            string key = row.Box.Text.Trim();
            if (key.Length == 0)
            {
                row.Generation++;
                row.VerifiedKey = null;
                row.Status.ForeColor = Muted;
                row.Status.Text = "Не указан — можно пропустить или настроить позже";
                return;
            }
            int generation = ++row.Generation;
            row.VerifiedKey = null;
            row.CheckButton.Enabled = false;
            row.Status.ForeColor = Muted;
            row.Status.Text = "Проверка ключа через API…";
            Thread worker = new Thread(delegate()
            {
                ProviderValidationResult validation = ProviderApi.Validate(row.Spec.Id, key, options.MockApiBase);
                try
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)delegate
                    {
                        if (row.Generation != generation) return;
                        row.CheckButton.Enabled = true;
                        if (validation.Ok)
                        {
                            row.VerifiedKey = key;
                            row.Status.ForeColor = OkColor;
                            row.Status.Text = "Ключ подтверждён — провайдер будет подключён";
                        }
                        else
                        {
                            row.VerifiedKey = null;
                            row.Status.ForeColor = WarnColor;
                            row.Status.Text = "Ошибка: " + validation.Message;
                        }
                    });
                }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void StartAdminVerify()
        {
            string key = adminBox.Text.Trim();
            if (key.Length == 0)
            {
                adminGeneration++;
                adminVerifiedKey = null;
                adminCheckButton.Enabled = true;
                adminStatus.ForeColor = Muted;
                adminStatus.Text = "Не указан — расход OpenChamber будет считаться по локальной базе OpenCode";
                return;
            }
            int generation = ++adminGeneration;
            adminVerifiedKey = null;
            adminCheckButton.Enabled = false;
            adminStatus.ForeColor = Muted;
            adminStatus.Text = "Проверка Admin API-ключа через API…";
            Thread worker = new Thread(delegate()
            {
                ProviderValidationResult validation = ProviderApi.ValidateOpenAIAdmin(key, options.MockApiBase);
                try
                {
                    if (IsDisposed) return;
                    BeginInvoke((Action)delegate
                    {
                        if (adminGeneration != generation) return;
                        adminCheckButton.Enabled = true;
                        if (validation.Ok)
                        {
                            adminVerifiedKey = key;
                            adminStatus.ForeColor = OkColor;
                            adminStatus.Text = "Admin-ключ подтверждён — расход OpenAI будет по данным кабинета (Admin API)";
                        }
                        else
                        {
                            adminVerifiedKey = null;
                            adminStatus.ForeColor = WarnColor;
                            adminStatus.Text = "Ошибка: " + validation.Message;
                        }
                    });
                }
                catch { }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void OnConnectClick(object sender, EventArgs e)
        {
            connectButton.Enabled = false;
            laterButton.Enabled = false;
            showKeys.Enabled = false;
            adminCheckButton.Enabled = false;
            bool allOk = true;
            ProviderRow firstBad = null;
            foreach (ProviderRow row in rows)
            {
                string key = row.Box.Text.Trim();
                if (key.Length == 0)
                {
                    row.Status.ForeColor = Muted;
                    row.Status.Text = "Не указан — провайдер пропущен";
                    row.VerifiedKey = null;
                    continue;
                }
                if (row.VerifiedKey == key) continue;
                row.Generation++;
                row.CheckButton.Enabled = false;
                row.Status.ForeColor = Muted;
                row.Status.Text = "Проверка ключа через API…";
                row.Status.Refresh();
                Application.DoEvents();
                ProviderValidationResult validation = ProviderApi.Validate(row.Spec.Id, key, options.MockApiBase);
                row.CheckButton.Enabled = true;
                if (validation.Ok)
                {
                    row.VerifiedKey = key;
                    row.Status.ForeColor = OkColor;
                    row.Status.Text = "Ключ подтверждён — провайдер будет подключён";
                }
                else
                {
                    row.VerifiedKey = null;
                    row.Status.ForeColor = WarnColor;
                    row.Status.Text = "Ошибка: " + validation.Message;
                    allOk = false;
                    if (firstBad == null) firstBad = row;
                }
                Application.DoEvents();
            }
            string adminKey = adminBox.Text.Trim();
            bool adminBad = false;
            if (adminKey.Length > 0 && adminVerifiedKey != adminKey)
            {
                adminGeneration++;
                adminStatus.ForeColor = Muted;
                adminStatus.Text = "Проверка Admin API-ключа через API…";
                adminStatus.Refresh();
                Application.DoEvents();
                ProviderValidationResult av = ProviderApi.ValidateOpenAIAdmin(adminKey, options.MockApiBase);
                adminCheckButton.Enabled = true;
                if (av.Ok)
                {
                    adminVerifiedKey = adminKey;
                    adminStatus.ForeColor = OkColor;
                    adminStatus.Text = "Admin-ключ подтверждён — расход OpenAI будет по данным кабинета (Admin API)";
                }
                else
                {
                    adminVerifiedKey = null;
                    adminStatus.ForeColor = WarnColor;
                    adminStatus.Text = "Ошибка: " + av.Message;
                    allOk = false;
                    adminBad = true;
                }
                Application.DoEvents();
            }
            else if (adminKey.Length == 0)
            {
                adminStatus.ForeColor = Muted;
                adminStatus.Text = "Не указан — расход OpenChamber будет считаться по локальной базе OpenCode";
            }
            if (!allOk)
            {
                connectButton.Enabled = true;
                laterButton.Enabled = true;
                showKeys.Enabled = true;
                adminCheckButton.Enabled = true;
                if (firstBad != null) firstBad.Box.Focus();
                else if (adminBad) adminBox.Focus();
                return;
            }
            ResultKeys.Clear();
            foreach (ProviderRow row in rows)
            {
                string key = row.Box.Text.Trim();
                if (key.Length > 0) ResultKeys[row.Spec.Id] = key;
            }
            ResultAdminKey = adminBox.Text.Trim();
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            InstallOptions opts = ParseArgs(args);
            string root = string.IsNullOrEmpty(opts.Root) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : opts.Root;
            opts.Root = root;
            if (opts.Components.Count == 0)
            {
                foreach (string key in InstallerEngine.ComponentOrder) opts.Components.Add(key);
            }

            if (opts.Silent)
            {
                return RunSilent(opts);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm(opts));
            return 0;
        }

        private static InstallOptions ParseArgs(string[] args)
        {
            InstallOptions opts = new InstallOptions();
            foreach (string raw in args)
            {
                string arg = raw.Trim();
                if (arg.Equals("/silent", StringComparison.OrdinalIgnoreCase) || arg.Equals("/s", StringComparison.OrdinalIgnoreCase) || arg.Equals("--silent", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Silent = true;
                }
                else if (arg.StartsWith("/components=", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string part in arg.Substring("/components=".Length).Split(','))
                    {
                        string key = part.Trim().ToLowerInvariant();
                        if (key.Length > 0) opts.Components.Add(key);
                    }
                }
                else if (arg.StartsWith("/app=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.AppPath = arg.Substring("/app=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/root=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Root = arg.Substring("/root=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/log=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.LogPath = arg.Substring("/log=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/deepseek=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.ProviderKeys["deepseek"] = arg.Substring("/deepseek=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/xai=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.ProviderKeys["xai"] = arg.Substring("/xai=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/openai=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.ProviderKeys["openai"] = arg.Substring("/openai=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/openai-admin=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.OpenAIAdminKey = arg.Substring("/openai-admin=".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/mock-api=", StringComparison.OrdinalIgnoreCase))
                {
                    opts.MockApiBase = arg.Substring("/mock-api=".Length).Trim().Trim('"');
                }
                else if (arg.Equals("/skip-api", StringComparison.OrdinalIgnoreCase))
                {
                    opts.SkipApi = true;
                }
                else if (arg.StartsWith("/app ", StringComparison.OrdinalIgnoreCase))
                {
                    opts.AppPath = arg.Substring("/app ".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/root ", StringComparison.OrdinalIgnoreCase))
                {
                    opts.Root = arg.Substring("/root ".Length).Trim().Trim('"');
                }
                else if (arg.StartsWith("/components ", StringComparison.OrdinalIgnoreCase))
                {
                    string val = arg.Substring("/components ".Length);
                    foreach (string part in val.Split(','))
                    {
                        string key = part.Trim().ToLowerInvariant();
                        if (key.Length > 0) opts.Components.Add(key);
                    }
                }
            }
            return opts;
        }

        private static int RunSilent(InstallOptions opts)
        {
            StringBuilder log = new StringBuilder();
            InstallResult result = null;
            Exception fatal = null;
            try
            {
                InstallerEngine engine = new InstallerEngine(opts, delegate(int percent, string message)
                {
                    if (percent >= 0) log.AppendLine("[" + percent.ToString().PadLeft(3) + "%] " + message);
                    else if (message != null) log.AppendLine(message);
                });
                result = engine.Run();
            }
            catch (Exception ex)
            {
                fatal = ex;
                log.AppendLine("FATAL: " + ex.ToString());
            }
            string logText = log.ToString();
            if (!string.IsNullOrEmpty(opts.LogPath))
            {
                try
                {
                    string parent = Path.GetDirectoryName(opts.LogPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.WriteAllText(opts.LogPath, logText, new UTF8Encoding(false));
                }
                catch { }
            }
            if (fatal != null) return 1;
            if (result != null && result.Errors.Count > 0) return 1;
            return 0;
        }
    }
}
