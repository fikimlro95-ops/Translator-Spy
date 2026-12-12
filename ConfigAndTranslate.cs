using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LensaTerjemah
{
    public class AppConfig
    {
        /// <summary>
        /// Mesin terjemahan aktif: "gemini", "google_free", atau "deepl".
        /// </summary>
        public string provider = "gemini";
        public string gemini_api_key = "";
        public string gemini_model = "gemini-flash-latest";
        public string deepl_api_key = "";
        public string source_lang = "EN";
        public string target_lang = "ID";
        public bool show_original_text = true;
        public bool start_fullscreen_standby = true;
        public bool double_tap_t_enabled = true;
        public bool auto_fallback_on_429 = true;
        /// <summary>Kepekatan latar kotak teks in-place (60..245, default 145).</summary>
        public int overlay_opacity = 145;
        /// <summary>Skala ukuran font in-place (0.75..1.60, default 1.0).</summary>
        public double font_scale = 1.0;
    }

    public class TranslationOutput
    {
        public string TranslatedText;
        public List<string> TranslatedBlocks;
        public string DetectedSourceLang;
        public string EngineLabel;
    }

    public static class ConfigManager
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static string GetConfigPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrEmpty(appData))
            {
                return Path.Combine(appData, "LensaTerjemah", "config.json");
            }
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        }

        public static AppConfig LoadOrCreate(out string configPath, out string warning)
        {
            configPath = GetConfigPath();
            warning = null;

            if (!File.Exists(configPath))
            {
                AppConfig cfg = new AppConfig();
                string err;
                if (!Save(cfg, configPath, out err))
                    warning = err;
                return cfg;
            }

            try
            {
                string content = File.ReadAllText(configPath, Encoding.UTF8);
                AppConfig cfg = Json.Deserialize<AppConfig>(content);
                if (cfg == null) cfg = new AppConfig();
                if (string.IsNullOrEmpty(cfg.provider)) cfg.provider = "gemini";
                if (cfg.gemini_api_key == null) cfg.gemini_api_key = "";
                if (string.IsNullOrEmpty(cfg.gemini_model)) cfg.gemini_model = "gemini-flash-latest";
                if (cfg.deepl_api_key == null) cfg.deepl_api_key = "";
                if (string.IsNullOrEmpty(cfg.source_lang)) cfg.source_lang = "EN";
                if (string.IsNullOrEmpty(cfg.target_lang)) cfg.target_lang = "ID";
                if (cfg.overlay_opacity < 60 || cfg.overlay_opacity > 245) cfg.overlay_opacity = 145;
                if (cfg.font_scale < 0.75 || cfg.font_scale > 1.60) cfg.font_scale = 1.0;
                return cfg;
            }
            catch (Exception ex)
            {
                warning = "Format config.json tidak valid (" + ex.Message + "). Memakai default.";
                return new AppConfig();
            }
        }

        public static bool Save(AppConfig cfg, string path, out string error)
        {
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string pretty =
                    "{\n" +
                    "  \"provider\": \"" + EscapeJson(cfg.provider ?? "gemini") + "\",\n" +
                    "  \"gemini_api_key\": \"" + EscapeJson(cfg.gemini_api_key ?? "") + "\",\n" +
                    "  \"gemini_model\": \"" + EscapeJson(string.IsNullOrWhiteSpace(cfg.gemini_model) ? "gemini-flash-latest" : cfg.gemini_model.Trim()) + "\",\n" +
                    "  \"deepl_api_key\": \"" + EscapeJson(cfg.deepl_api_key ?? "") + "\",\n" +
                    "  \"source_lang\": \"" + EscapeJson(cfg.source_lang ?? "EN") + "\",\n" +
                    "  \"target_lang\": \"" + EscapeJson(cfg.target_lang ?? "ID") + "\",\n" +
                    "  \"show_original_text\": " + (cfg.show_original_text ? "true" : "false") + ",\n" +
                    "  \"start_fullscreen_standby\": " + (cfg.start_fullscreen_standby ? "true" : "false") + ",\n" +
                    "  \"double_tap_t_enabled\": " + (cfg.double_tap_t_enabled ? "true" : "false") + ",\n" +
                    "  \"auto_fallback_on_429\": " + (cfg.auto_fallback_on_429 ? "true" : "false") + ",\n" +
                    "  \"overlay_opacity\": " + Math.Max(60, Math.Min(245, cfg.overlay_opacity)) + ",\n" +
                    "  \"font_scale\": " + Math.Max(0.75, Math.Min(1.60, cfg.font_scale)).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "\n" +
                    "}\n";

                File.WriteAllText(path, pretty, Encoding.UTF8);
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "Gagal menyimpan config.json: " + ex.Message;
                return false;
            }
        }

        private static string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
        }
    }

    public static class TranslatorService
    {
        private static readonly HttpClient Client;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, TranslationOutput> Cache = new Dictionary<string, TranslationOutput>();
        private static readonly Queue<string> CacheOrder = new Queue<string>();
        private const int MaxCacheEntries = 80;

        static TranslatorService()
        {
            // Wajib di .NET Framework 4.8 agar TLS 1.2 aktif untuk HTTPS
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Client = new HttpClient();
            Client.Timeout = TimeSpan.FromSeconds(20);
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("LensaTerjemah/0.2");
        }

        public static async Task<TranslationOutput> TranslateBlocksAsync(
            AppConfig cfg,
            string configPath,
            List<string> blocks,
            string sourceCode,
            string sourceDisplay,
            string targetCode,
            string targetDisplay,
            string deeplTargetCode)
        {
            // Bersihkan newline internal tiap blok agar 1 baris = 1 blok posisi
            List<string> cleanBlocks = new List<string>(blocks.Count);
            foreach (string b in blocks)
            {
                cleanBlocks.Add((b ?? "").Replace("\r", " ").Replace("\n", " ").Trim());
            }

            string provider = (cfg.provider ?? "gemini").ToLowerInvariant();
            string cacheKey = provider + "|" + (sourceCode ?? "Auto") + "|" + (targetCode ?? "ID") + "|" + string.Join("\u001E", cleanBlocks);

            // Cek cache RAM terlebih dahulu (instan 0 ms & hemat kuota API)
            lock (CacheLock)
            {
                TranslationOutput cached;
                if (Cache.TryGetValue(cacheKey, out cached))
                {
                    return new TranslationOutput
                    {
                        TranslatedText = cached.TranslatedText,
                        TranslatedBlocks = new List<string>(cached.TranslatedBlocks),
                        DetectedSourceLang = cached.DetectedSourceLang,
                        EngineLabel = cached.EngineLabel + " • Cache"
                    };
                }
            }

            TranslationOutput result;
            if (provider == "google_free")
            {
                result = await TranslateBlocksGoogleFreeAsync(cleanBlocks, sourceCode, targetCode);
            }
            else if (provider == "deepl")
            {
                result = await TranslateBlocksDeepLAsync(cfg.deepl_api_key, configPath, cleanBlocks, sourceCode == "Auto" ? null : sourceCode, deeplTargetCode);
            }
            else
            {
                bool hitRateLimit = false;
                result = null;
                try
                {
                    result = await TranslateBlocksGeminiAsync(cfg.gemini_api_key, cfg.gemini_model, configPath, cleanBlocks, sourceDisplay, targetDisplay);
                }
                catch (GeminiRateLimitException)
                {
                    if (!cfg.auto_fallback_on_429)
                        throw new InvalidOperationException("Batas permintaan Google AI Studio tercapai (429). Tunggu beberapa detik atau aktifkan Auto-Fallback di Pengaturan.");
                    hitRateLimit = true;
                }

                if (hitRateLimit)
                {
                    result = await TranslateBlocksGoogleFreeAsync(cleanBlocks, sourceCode, targetCode);
                    result.EngineLabel = "Google Gratis (Fallback 429)";
                }
            }

            // Simpan ke cache RAM (hanya jika tidak fallback error sementara)
            if (result != null && result.TranslatedBlocks != null && !result.EngineLabel.Contains("Fallback"))
            {
                lock (CacheLock)
                {
                    if (!Cache.ContainsKey(cacheKey))
                    {
                        if (CacheOrder.Count >= MaxCacheEntries)
                        {
                            string oldest = CacheOrder.Dequeue();
                            Cache.Remove(oldest);
                        }
                        CacheOrder.Enqueue(cacheKey);
                    }
                    Cache[cacheKey] = new TranslationOutput
                    {
                        TranslatedText = result.TranslatedText,
                        TranslatedBlocks = new List<string>(result.TranslatedBlocks),
                        DetectedSourceLang = result.DetectedSourceLang,
                        EngineLabel = result.EngineLabel
                    };
                }
            }

            return result;
        }

        private static async Task<TranslationOutput> TranslateBlocksGoogleFreeAsync(
            List<string> blocks,
            string sourceCode,
            string targetCode)
        {
            string joined = string.Join("\n", blocks);
            TranslationOutput raw = await TranslateGoogleFreeAsync(joined, sourceCode, targetCode);
            List<string> split = AlignLinesToBlocks(raw.TranslatedText, blocks.Count);
            raw.TranslatedBlocks = split;
            raw.TranslatedText = string.Join("\n", split);
            return raw;
        }

        private static async Task<TranslationOutput> TranslateBlocksGeminiAsync(
            string apiKey,
            string model,
            string configPath,
            List<string> blocks,
            string sourceDisplay,
            string targetDisplay)
        {
            if (blocks.Count == 1)
            {
                TranslationOutput single = await TranslateGeminiAsync(apiKey, model, configPath, blocks[0], sourceDisplay, targetDisplay);
                single.TranslatedBlocks = new List<string> { single.TranslatedText };
                return single;
            }

            StringBuilder numbered = new StringBuilder();
            for (int i = 0; i < blocks.Count; i++)
            {
                numbered.Append("[").Append(i + 1).Append("] ").AppendLine(blocks[i]);
            }

            string prompt =
                "Terjemahkan setiap baris bernomor berikut dari bahasa " + sourceDisplay + " ke bahasa " + targetDisplay +
                " secara natural dan ringkas. Pertahankan nomor [1], [2], dst. persis di awal setiap baris, " +
                "jumlah baris HARUS sama persis (" + blocks.Count + " baris), tanpa penjelasan tambahan:\n\n" +
                numbered.ToString();

            string key = (apiKey ?? "").Trim();
            if (key.Length == 0)
            {
                throw new InvalidOperationException(
                    "API key Google AI Studio (Gemini) belum diisi.\n" +
                    "Klik tombol ⚙ (atau ikon System Tray → Pengaturan) untuk memasukkan API key dari aistudio.google.com,\n" +
                    "atau ganti mesin terjemahan ke 'Gratis (Tanpa API Key)'.\n" +
                    "File konfigurasi: " + configPath);
            }

            string activeModel = string.IsNullOrWhiteSpace(model) ? "gemini-flash-latest" : model.Trim();
            TranslationOutput raw = await ExecuteGeminiWithFallbackAsync(key, activeModel, prompt);

            List<string> parsed = ParseNumberedLines(raw.TranslatedText, blocks.Count);
            raw.TranslatedBlocks = parsed;
            raw.TranslatedText = string.Join("\n", parsed);
            return raw;
        }

        private static async Task<TranslationOutput> TranslateBlocksDeepLAsync(
            string apiKey,
            string configPath,
            List<string> blocks,
            string sourceLang,
            string targetLang)
        {
            string key = (apiKey ?? "").Trim();
            if (key.Length == 0)
            {
                throw new InvalidOperationException(
                    "API key DeepL belum diisi.\n" +
                    "Klik tombol ⚙ (atau ikon System Tray → Pengaturan) untuk mengisi API key,\n" +
                    "atau ubah mesin terjemahan ke Google AI Studio (Gemini) / Gratis.\n" +
                    "File konfigurasi: " + configPath);
            }

            string endpoint = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
                ? "https://api-free.deepl.com/v2/translate"
                : "https://api.deepl.com/v2/translate";

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["text"] = blocks.ToArray();
            if (!string.IsNullOrEmpty(sourceLang))
            {
                payload["source_lang"] = sourceLang;
            }
            payload["target_lang"] = targetLang;

            string jsonBody = Json.Serialize(payload);

            HttpResponseMessage resp;
            try
            {
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    resp = await Client.SendAsync(req);
                }
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException("Koneksi ke server DeepL timeout.\nPeriksa koneksi internet Anda.");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException("Tidak dapat terhubung ke server DeepL.\nPeriksa koneksi internet Anda.");
            }

            using (resp)
            {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 403)
                        throw new InvalidOperationException("API key DeepL ditolak (403 Forbidden).\nPastikan API key benar dan sesuai akun Free (:fx) atau Pro.");
                    if (code == 429)
                        throw new InvalidOperationException("Terlalu banyak permintaan ke DeepL (429). Tunggu beberapa detik lalu coba lagi.");
                    if (code == 456)
                        throw new InvalidOperationException("Kuota karakter bulanan DeepL Anda sudah habis (456 Quota Exceeded).");
                    throw new InvalidOperationException("DeepL mengembalikan error HTTP " + code + ": " + body);
                }

                Dictionary<string, object> parsed = Json.Deserialize<Dictionary<string, object>>(body);
                ArrayList arr = parsed != null && parsed.ContainsKey("translations")
                    ? parsed["translations"] as ArrayList
                    : null;
                if (arr == null || arr.Count == 0)
                    throw new InvalidOperationException("Server DeepL mengembalikan hasil terjemahan kosong.");

                List<string> results = new List<string>();
                string detected = null;
                foreach (object o in arr)
                {
                    Dictionary<string, object> item = o as Dictionary<string, object>;
                    if (item == null) continue;
                    results.Add(item.ContainsKey("text") ? Convert.ToString(item["text"]) : "");
                    if (detected == null && item.ContainsKey("detected_source_language"))
                        detected = Convert.ToString(item["detected_source_language"]);
                }

                while (results.Count < blocks.Count) results.Add("");

                return new TranslationOutput
                {
                    TranslatedBlocks = results,
                    TranslatedText = string.Join("\n", results),
                    DetectedSourceLang = detected,
                    EngineLabel = "DeepL"
                };
            }
        }

        private static List<string> AlignLinesToBlocks(string translated, int expectedCount)
        {
            string[] raw = (translated ?? "").Replace("\r\n", "\n").Split('\n');
            List<string> lines = new List<string>();
            foreach (string r in raw)
            {
                string trimmed = r.Trim();
                if (trimmed.Length > 0) lines.Add(trimmed);
            }

            List<string> aligned = new List<string>(expectedCount);
            if (lines.Count == expectedCount)
            {
                return lines;
            }
            for (int i = 0; i < expectedCount; i++)
            {
                if (i < lines.Count)
                    aligned.Add(lines[i]);
                else
                    aligned.Add("");
            }
            // Jika ada sisa baris lebih, gabungkan ke blok terakhir
            if (lines.Count > expectedCount && expectedCount > 0)
            {
                for (int i = expectedCount; i < lines.Count; i++)
                {
                    aligned[expectedCount - 1] += " " + lines[i];
                }
            }
            return aligned;
        }

        private static List<string> ParseNumberedLines(string translated, int expectedCount)
        {
            string[] raw = (translated ?? "").Replace("\r\n", "\n").Split('\n');
            string[] slots = new string[expectedCount];
            List<string> fallback = new List<string>();

            foreach (string r in raw)
            {
                string line = r.Trim();
                if (line.Length == 0) continue;
                fallback.Add(line);

                if (line.StartsWith("["))
                {
                    int close = line.IndexOf(']');
                    int num;
                    if (close > 1 && int.TryParse(line.Substring(1, close - 1), out num) && num >= 1 && num <= expectedCount)
                    {
                        slots[num - 1] = line.Substring(close + 1).Trim();
                    }
                }
            }

            List<string> result = new List<string>(expectedCount);
            for (int i = 0; i < expectedCount; i++)
            {
                if (!string.IsNullOrEmpty(slots[i]))
                    result.Add(slots[i]);
                else if (i < fallback.Count)
                    result.Add(fallback[i]);
                else
                    result.Add("");
            }
            return result;
        }

        private static async Task<TranslationOutput> ExecuteGeminiWithFallbackAsync(string key, string activeModel, string prompt)
        {
            bool modelNotFound = false;
            try
            {
                return await CallGeminiGenerateAsync(key, activeModel, prompt);
            }
            catch (GeminiModelNotFoundException)
            {
                modelNotFound = true;
            }

            if (modelNotFound)
            {
                List<string> candidates = await DiscoverFlashCandidatesAsync(key, activeModel);
                foreach (string cand in candidates)
                {
                    try
                    {
                        return await CallGeminiGenerateAsync(key, cand, prompt);
                    }
                    catch (GeminiModelNotFoundException)
                    {
                    }
                }

                string sampleList = candidates.Count == 0
                    ? "(daftar model kosong / gagal dibaca)"
                    : string.Join(", ", candidates.GetRange(0, Math.Min(6, candidates.Count)));

                throw new InvalidOperationException(
                    "Model Gemini '" + activeModel + "' tidak ditemukan (404).\n" +
                    "Kandidat yang dicoba: " + sampleList + ".\n" +
                    "Buka Pengaturan (⚙) untuk mengisi nama model yang aktif di akun Anda, atau ganti mesin ke 'Gratis (Tanpa API Key)'.");
            }

            throw new InvalidOperationException("Gagal memanggil Gemini API.");
        }

        /// <summary>
        /// Terjemahan menggunakan Google AI Studio (Gemini API).
        /// </summary>
        private static async Task<TranslationOutput> TranslateGeminiAsync(
            string apiKey,
            string model,
            string configPath,
            string text,
            string sourceDisplay,
            string targetDisplay)
        {
            string key = (apiKey ?? "").Trim();
            if (key.Length == 0)
            {
                throw new InvalidOperationException(
                    "API key Google AI Studio (Gemini) belum diisi.\n" +
                    "Klik tombol ⚙ (atau ikon System Tray → Pengaturan) untuk memasukkan API key dari aistudio.google.com,\n" +
                    "atau ganti mesin terjemahan ke 'Gratis (Tanpa API Key)'.\n" +
                    "File konfigurasi: " + configPath);
            }

            string activeModel = string.IsNullOrWhiteSpace(model) ? "gemini-flash-latest" : model.Trim();
            string prompt =
                "Terjemahkan teks berikut dari bahasa " + sourceDisplay + " ke bahasa " + targetDisplay +
                " secara natural, ringkas, dan akurat sesuai konteks. " +
                "Balas HANYA dengan hasil terjemahannya saja tanpa tanda kutip atau penjelasan tambahan.\n\n" +
                text;

            bool modelNotFound = false;
            try
            {
                return await CallGeminiGenerateAsync(key, activeModel, prompt);
            }
            catch (GeminiModelNotFoundException)
            {
                modelNotFound = true;
            }

            if (modelNotFound)
            {
                // Model tidak ditemukan (404) -> ambil daftar model aktif dari akun ini dan coba satu per satu
                List<string> candidates = await DiscoverFlashCandidatesAsync(key, activeModel);
                foreach (string cand in candidates)
                {
                    try
                    {
                        return await CallGeminiGenerateAsync(key, cand, prompt);
                    }
                    catch (GeminiModelNotFoundException)
                    {
                        // Lanjut coba kandidat berikutnya
                    }
                }

                string sampleList = candidates.Count == 0
                    ? "(daftar model kosong / gagal dibaca)"
                    : string.Join(", ", candidates.GetRange(0, Math.Min(6, candidates.Count)));

                throw new InvalidOperationException(
                    "Model Gemini '" + activeModel + "' tidak ditemukan (404).\n" +
                    "Kandidat yang dicoba: " + sampleList + ".\n" +
                    "Buka Pengaturan (⚙) untuk mengisi nama model yang aktif di akun Anda, atau ganti mesin ke 'Gratis (Tanpa API Key)'.");
            }

            throw new InvalidOperationException("Gagal memanggil Gemini API.");
        }

        private class GeminiModelNotFoundException : Exception
        {
            public GeminiModelNotFoundException(string msg) : base(msg) { }
        }

        private class GeminiRateLimitException : Exception
        {
            public GeminiRateLimitException(string msg) : base(msg) { }
        }

        private static async Task<List<string>> DiscoverFlashCandidatesAsync(string apiKey, string excludeModel)
        {
            List<string> flashList = new List<string>();
            List<string> otherList = new List<string>();
            try
            {
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100"))
                {
                    req.Headers.Add("x-goog-api-key", apiKey);
                    using (HttpResponseMessage resp = await Client.SendAsync(req))
                    {
                        if (!resp.IsSuccessStatusCode) return flashList;
                        string body = await resp.Content.ReadAsStringAsync();
                        Dictionary<string, object> parsed = Json.Deserialize<Dictionary<string, object>>(body);
                        ArrayList models = parsed != null && parsed.ContainsKey("models")
                            ? parsed["models"] as ArrayList
                            : null;
                        if (models == null) return flashList;

                        foreach (object itemObj in models)
                        {
                            Dictionary<string, object> m = itemObj as Dictionary<string, object>;
                            if (m == null || !m.ContainsKey("name")) continue;

                            string rawName = Convert.ToString(m["name"]) ?? "";
                            string shortName = rawName.StartsWith("models/") ? rawName.Substring(7) : rawName;
                            string lower = shortName.ToLowerInvariant();

                            if (string.Equals(shortName, excludeModel, StringComparison.OrdinalIgnoreCase))
                                continue;

                            // Lewati model non-teks
                            if (!lower.StartsWith("gemini-") ||
                                lower.Contains("embedding") ||
                                lower.Contains("tts") ||
                                lower.Contains("image") ||
                                lower.Contains("audio") ||
                                lower.Contains("robotics") ||
                                lower.Contains("computer-use"))
                                continue;

                            bool supportsGen = false;
                            ArrayList methods = m.ContainsKey("supportedGenerationMethods")
                                ? m["supportedGenerationMethods"] as ArrayList
                                : null;
                            if (methods != null)
                            {
                                foreach (object meth in methods)
                                {
                                    if (string.Equals(Convert.ToString(meth), "generateContent", StringComparison.OrdinalIgnoreCase))
                                    {
                                        supportsGen = true;
                                        break;
                                    }
                                }
                            }
                            if (!supportsGen) continue;

                            if (lower.Contains("flash"))
                                flashList.Add(shortName);
                            else
                                otherList.Add(shortName);
                        }
                    }
                }
            }
            catch
            {
                // Abaikan error jaringan sekunder
            }

            // Urutkan terbalik agar versi terbaru (mis. gemini-3.x / gemini-2.5) dicoba lebih dulu
            flashList.Sort((a, b) => string.Compare(b, a, StringComparison.OrdinalIgnoreCase));
            otherList.Sort((a, b) => string.Compare(b, a, StringComparison.OrdinalIgnoreCase));
            flashList.AddRange(otherList);
            return flashList;
        }

        private static async Task<TranslationOutput> CallGeminiGenerateAsync(
            string key,
            string activeModel,
            string prompt)
        {
            string endpoint = "https://generativelanguage.googleapis.com/v1beta/models/" +
                              Uri.EscapeDataString(activeModel) + ":generateContent";

            Dictionary<string, object> part = new Dictionary<string, object>();
            part["text"] = prompt;

            Dictionary<string, object> contentObj = new Dictionary<string, object>();
            contentObj["parts"] = new object[] { part };

            Dictionary<string, object> genCfg = new Dictionary<string, object>();
            genCfg["temperature"] = 0.2;

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["contents"] = new object[] { contentObj };
            payload["generationConfig"] = genCfg;

            string jsonBody = Json.Serialize(payload);

            HttpResponseMessage resp;
            try
            {
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    req.Headers.Add("x-goog-api-key", key);
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    resp = await Client.SendAsync(req);
                }
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException(
                    "Koneksi ke Google AI Studio (Gemini) timeout.\nPeriksa koneksi internet, Wi-Fi, proxy, atau firewall Anda.");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(
                    "Tidak dapat terhubung ke Google AI Studio (Gemini).\nPeriksa koneksi internet, Wi-Fi, proxy, atau firewall Anda.");
            }

            using (resp)
            {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 404)
                        throw new GeminiModelNotFoundException("Model '" + activeModel + "' tidak ditemukan.");
                    if (code == 400 || code == 401 || code == 403)
                        throw new InvalidOperationException("API key Google AI Studio ditolak (" + code + ").\nPastikan API key dari aistudio.google.com benar.");
                    if (code == 429)
                        throw new GeminiRateLimitException("Batas permintaan Google AI Studio tercapai (429).");
                    throw new InvalidOperationException("Google AI Studio mengembalikan error HTTP " + code + ": " + body);
                }

                Dictionary<string, object> parsed = Json.Deserialize<Dictionary<string, object>>(body);
                ArrayList candidates = parsed != null && parsed.ContainsKey("candidates")
                    ? parsed["candidates"] as ArrayList
                    : null;

                if (candidates == null || candidates.Count == 0)
                    throw new InvalidOperationException("Gemini tidak mengembalikan hasil terjemahan.");

                Dictionary<string, object> first = candidates[0] as Dictionary<string, object>;
                Dictionary<string, object> respContent = first != null && first.ContainsKey("content")
                    ? first["content"] as Dictionary<string, object>
                    : null;
                ArrayList parts = respContent != null && respContent.ContainsKey("parts")
                    ? respContent["parts"] as ArrayList
                    : null;

                StringBuilder sb = new StringBuilder();
                if (parts != null)
                {
                    foreach (object p in parts)
                    {
                        Dictionary<string, object> pd = p as Dictionary<string, object>;
                        if (pd != null && pd.ContainsKey("text"))
                        {
                            sb.Append(Convert.ToString(pd["text"]));
                        }
                    }
                }

                string translated = sb.ToString().Trim();
                if (translated.Length == 0)
                    throw new InvalidOperationException("Hasil terjemahan dari Gemini kosong.");

                return new TranslationOutput
                {
                    TranslatedText = translated,
                    DetectedSourceLang = null,
                    EngineLabel = activeModel
                };
            }
        }

        /// <summary>
        /// Terjemahan gratis tanpa API key menggunakan endpoint Google Translate.
        /// </summary>
        private static async Task<TranslationOutput> TranslateGoogleFreeAsync(
            string text,
            string sourceCode,
            string targetCode)
        {
            string sl = (sourceCode == null || sourceCode.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                ? "auto"
                : ToGoogleLangCode(sourceCode);
            string tl = ToGoogleLangCode(targetCode);

            string url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=" +
                         Uri.EscapeDataString(sl) + "&tl=" + Uri.EscapeDataString(tl) +
                         "&dt=t&q=" + Uri.EscapeDataString(text);

            HttpResponseMessage resp;
            try
            {
                resp = await Client.GetAsync(url);
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException(
                    "Koneksi ke Google Translate timeout.\nPeriksa koneksi internet Anda.");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(
                    "Tidak dapat terhubung ke Google Translate.\nPeriksa koneksi internet Anda.");
            }

            using (resp)
            {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("Google Translate mengembalikan error HTTP " + (int)resp.StatusCode + ".");
                }

                object rootObj = Json.DeserializeObject(body);
                object[] root = rootObj as object[];
                if (root == null || root.Length == 0)
                    throw new InvalidOperationException("Format respons Google Translate tidak dikenali.");

                object[] segments = root[0] as object[];
                StringBuilder sb = new StringBuilder();
                if (segments != null)
                {
                    foreach (object segObj in segments)
                    {
                        object[] seg = segObj as object[];
                        if (seg != null && seg.Length > 0 && seg[0] != null)
                        {
                            sb.Append(Convert.ToString(seg[0]));
                        }
                    }
                }

                string detected = root.Length > 2 && root[2] != null ? Convert.ToString(root[2]).ToUpperInvariant() : null;

                return new TranslationOutput
                {
                    TranslatedText = sb.ToString().Trim(),
                    DetectedSourceLang = detected,
                    EngineLabel = "Google Gratis"
                };
            }
        }

        private static string ToGoogleLangCode(string code)
        {
            string c = (code ?? "id").ToLowerInvariant();
            if (c == "zh") return "zh-CN";
            return c;
        }

        /// <summary>
        /// Terjemahan menggunakan DeepL API v2.
        /// </summary>
        private static async Task<TranslationOutput> TranslateDeepLAsync(
            string apiKey,
            string configPath,
            string text,
            string sourceLang,
            string targetLang)
        {
            string key = (apiKey ?? "").Trim();
            if (key.Length == 0)
            {
                throw new InvalidOperationException(
                    "API key DeepL belum diisi.\n" +
                    "Klik tombol ⚙ (atau ikon System Tray → Pengaturan) untuk mengisi API key,\n" +
                    "atau ubah mesin terjemahan ke Google AI Studio (Gemini) / Gratis.\n" +
                    "File konfigurasi: " + configPath);
            }

            string endpoint = key.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
                ? "https://api-free.deepl.com/v2/translate"
                : "https://api.deepl.com/v2/translate";

            Dictionary<string, object> payload = new Dictionary<string, object>();
            payload["text"] = new string[] { text };
            if (!string.IsNullOrEmpty(sourceLang))
            {
                payload["source_lang"] = sourceLang;
            }
            payload["target_lang"] = targetLang;

            string jsonBody = Json.Serialize(payload);

            HttpResponseMessage resp;
            try
            {
                using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, endpoint))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("DeepL-Auth-Key", key);
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                    resp = await Client.SendAsync(req);
                }
            }
            catch (TaskCanceledException)
            {
                throw new InvalidOperationException(
                    "Koneksi ke server DeepL timeout.\nPeriksa koneksi internet, Wi-Fi, proxy, atau firewall Anda.");
            }
            catch (HttpRequestException)
            {
                throw new InvalidOperationException(
                    "Tidak dapat terhubung ke server DeepL.\nPeriksa koneksi internet, Wi-Fi, proxy, atau firewall Anda.");
            }

            using (resp)
            {
                string body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    if (code == 403)
                        throw new InvalidOperationException("API key DeepL ditolak (403 Forbidden).\nPastikan API key benar dan sesuai akun Free (:fx) atau Pro.");
                    if (code == 429)
                        throw new InvalidOperationException("Terlalu banyak permintaan ke DeepL (429). Tunggu beberapa detik lalu coba lagi.");
                    if (code == 456)
                        throw new InvalidOperationException("Kuota karakter bulanan DeepL Anda sudah habis (456 Quota Exceeded).");
                    if (code >= 500)
                        throw new InvalidOperationException("Server DeepL sedang mengalami gangguan (" + code + "). Coba lagi nanti.");
                    throw new InvalidOperationException("DeepL mengembalikan error HTTP " + code + ": " + body);
                }

                Dictionary<string, object> parsed = Json.Deserialize<Dictionary<string, object>>(body);
                ArrayList arr = parsed != null && parsed.ContainsKey("translations")
                    ? parsed["translations"] as ArrayList
                    : null;
                if (arr == null || arr.Count == 0)
                    throw new InvalidOperationException("Server DeepL mengembalikan hasil terjemahan kosong.");

                Dictionary<string, object> item = arr[0] as Dictionary<string, object>;
                string translated = item != null && item.ContainsKey("text") ? Convert.ToString(item["text"]) : "";
                string detected = item != null && item.ContainsKey("detected_source_language")
                    ? Convert.ToString(item["detected_source_language"])
                    : null;

                return new TranslationOutput
                {
                    TranslatedText = translated,
                    DetectedSourceLang = detected,
                    EngineLabel = "DeepL"
                };
            }
        }
    }
}
