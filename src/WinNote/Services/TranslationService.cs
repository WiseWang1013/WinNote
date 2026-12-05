using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace WinNote.Services;

/// <summary>
/// 3.5 翻译服务。默认使用 MyMemory 免费接口，不需要 API Key。
/// 离线模型后续通过 WinNote-Models 目录接入，这个入口保持不变。
/// </summary>
public sealed class TranslationService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    public async Task<string> TranslateAsync(
        string text,
        string from,
        string to,
        string provider = "mymemory",
        string? apiKey = null,
        string? region = null,
        string? modelsDir = null)
    {
        text = (text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("没有可翻译的文字。", nameof(text));
        }
        if (text.Length > 5000)
        {
            text = text[..5000];
        }

        return (provider ?? "mymemory").ToLowerInvariant() switch
        {
            "deepl" => await TranslateDeepLAsync(text, from, to, apiKey),
            "microsoft" => await TranslateMicrosoftEdgeAsync(text, from, to),
            "microsoft-official" => await TranslateMicrosoftAsync(text, from, to, apiKey, region),
            "volcengine" => await TranslateVolcengineWebAsync(text, from, to),
            "yandex" => await TranslateYandexAsync(text, from, to),
            "google" => await TranslateGoogleAsync(text, from, to, apiKey),
            "offline" => await TranslateOfflineAsync(text, from, to, modelsDir),
            _ => await TranslateMyMemoryAsync(text, from, to),
        };
    }

    private static async Task<string> TranslateMicrosoftEdgeAsync(string text, string from, string to)
    {
        var source = string.IsNullOrWhiteSpace(from) || from == "auto" ? "" : MicrosoftLanguage(from);
        var target = MicrosoftLanguage(to);
        var url = "https://edge.microsoft.com/translate/translatetext?from="
                  + Uri.EscapeDataString(source)
                  + "&to=" + Uri.EscapeDataString(target)
                  + "&isEnterpriseClient=false";
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        request.Headers.TryAddWithoutValidation("Origin", "https://edge.microsoft.com");
        request.Content = new StringContent(
            JsonSerializer.Serialize(new[] { text }),
            System.Text.Encoding.UTF8,
            "application/json");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Microsoft Edge 翻译请求失败，请稍后重试。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        if (document.RootElement.GetArrayLength() == 0
            || !document.RootElement[0].TryGetProperty("translations", out var translations)
            || translations.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Microsoft Edge 翻译没有返回译文。");
        }
        return WebUtility.HtmlDecode(translations[0].GetProperty("text").GetString() ?? "").Trim();
    }

    private static async Task<string> TranslateVolcengineWebAsync(string text, string from, string to)
    {
        var source = string.IsNullOrWhiteSpace(from) || from == "auto" ? "auto" : VolcLanguage(from);
        var target = VolcLanguage(to);
        var body = JsonSerializer.Serialize(new
        {
            source_language = source,
            target_language = target,
            text,
        });
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://translate.volcengine.com/crx/translate/v1/");
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("火山翻译网页接口请求失败，请稍后重试。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
        if (root.TryGetProperty("base_resp", out var baseResp)
            && baseResp.TryGetProperty("status_code", out var status)
            && status.GetInt32() != 0)
        {
            throw new InvalidOperationException("火山翻译网页接口返回错误。");
        }
        if (!root.TryGetProperty("translation", out var translation)
            || string.IsNullOrWhiteSpace(translation.GetString()))
        {
            throw new InvalidOperationException("火山翻译网页接口没有返回译文。");
        }
        return WebUtility.HtmlDecode(translation.GetString() ?? "").Trim();
    }

    private static async Task<string> TranslateYandexAsync(string text, string from, string to)
    {
        var source = string.IsNullOrWhiteSpace(from) || from == "auto" ? "" : YandexLanguage(from);
        var target = YandexLanguage(to);
        var id = Guid.NewGuid().ToString("N") + "-0-0";
        var url = "https://translate.yandex.net/api/v1/tr.json/translate?id="
                  + id + "&srv=android&target_lang=" + Uri.EscapeDataString(target)
                  + "&text=" + Uri.EscapeDataString(text);
        if (!string.IsNullOrWhiteSpace(source))
        {
            url += "&source_lang=" + Uri.EscapeDataString(source);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Yandex 翻译请求失败，请稍后重试。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
        if (root.TryGetProperty("code", out var code) && code.GetInt32() != 200)
        {
            throw new InvalidOperationException("Yandex 翻译返回错误。");
        }
        if (!root.TryGetProperty("text", out var parts) || parts.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Yandex 翻译没有返回译文。");
        }
        return string.Concat(parts.EnumerateArray().Select(part => part.GetString()));
    }

    private static async Task<string> TranslateGoogleAsync(string text, string from, string to, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Google 翻译需要 API Key，请先在翻译设置里填写。");
        }
        var target = MapLanguage(to);
        var source = string.IsNullOrWhiteSpace(from) || from == "auto" ? null : MapLanguage(from);
        var body = new Dictionary<string, object>
        {
            ["q"] = new[] { text },
            ["target"] = target,
            ["format"] = "text",
        };
        if (source != null) body["source"] = source;
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            "https://translation.googleapis.com/language/translate/v2?key=" + Uri.EscapeDataString(apiKey));
        request.Content = new StringContent(
            JsonSerializer.Serialize(body),
            System.Text.Encoding.UTF8,
            "application/json");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Google 翻译失败，请检查 API Key 或额度。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        if (!document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("translations", out var translations)
            || translations.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Google 翻译没有返回译文。");
        }
        return WebUtility.HtmlDecode(translations[0].GetProperty("translatedText").GetString() ?? "").Trim();
    }

    private static string MicrosoftLanguage(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh-hans" => "zh-Hans",
            "zh-tw" or "zh-hant" => "zh-Hant",
            "auto" => "",
            _ => language,
        };
    }

    private static string YandexLanguage(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh-hans" => "zh",
            "zh-tw" or "zh-hant" => "zh",
            _ => language,
        };
    }

    private static string VolcLanguage(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh-hans" => "zh",
            "zh-tw" or "zh-hant" => "zh-Hant",
            "auto" => "auto",
            _ => language,
        };
    }

    private static async Task<string> TranslateOfflineAsync(
        string text,
        string from,
        string to,
        string? modelsDir)
    {
        if (string.IsNullOrWhiteSpace(modelsDir))
        {
            throw new InvalidOperationException("没有配置 WinNote-Models 目录。");
        }

        var sidecar = Path.Combine(modelsDir, "translate", "winnote-translate.exe");
        if (!File.Exists(sidecar))
        {
            throw new InvalidOperationException(
                "还没有安装离线翻译引擎。请把 winnote-translate.exe 和模型放到 WinNote-Models\\translate。");
        }

        var request = JsonSerializer.Serialize(new
        {
            text,
            from = string.IsNullOrWhiteSpace(from) ? "auto" : from,
            to = string.IsNullOrWhiteSpace(to) ? "zh-CN" : to,
            models = Path.Combine(modelsDir, "translate", "models"),
        });

        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = sidecar,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8,
            },
        };
        process.Start();
        await process.StandardInput.WriteLineAsync(request);
        await process.StandardInput.FlushAsync();
        process.StandardInput.Close();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
        {
            throw new InvalidOperationException("离线翻译引擎没有返回结果。");
        }

        using var document = JsonDocument.Parse(output);
        if (!document.RootElement.TryGetProperty("ok", out var ok) || !ok.GetBoolean()
            || !document.RootElement.TryGetProperty("text", out var result))
        {
            var error = document.RootElement.TryGetProperty("error", out var detail)
                ? detail.GetString()
                : "离线翻译失败";
            throw new InvalidOperationException(error ?? "离线翻译失败");
        }
        return result.GetString() ?? "";
    }

    private static async Task<string> TranslateMyMemoryAsync(string text, string from, string to)
    {
        var source = string.IsNullOrWhiteSpace(from) || from == "auto" ? "en" : from;
        var target = string.IsNullOrWhiteSpace(to) ? "zh-CN" : to;
        var pair = $"{MapLanguage(source)}|{MapLanguage(target)}";
        var url = "https://api.mymemory.translated.net/get?q="
                  + Uri.EscapeDataString(text)
                  + "&langpair=" + Uri.EscapeDataString(pair);

        using var response = await Http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("在线翻译服务暂时不可用。");
        }

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;

        if (root.TryGetProperty("responseStatus", out var status)
            && status.ValueKind == JsonValueKind.Number
            && status.GetInt32() is < 200 or >= 300)
        {
            var message = root.TryGetProperty("responseDetails", out var detail)
                ? detail.GetString()
                : "在线翻译失败";
            throw new InvalidOperationException(message ?? "在线翻译失败");
        }

        if (!root.TryGetProperty("responseData", out var data)
            || !data.TryGetProperty("translatedText", out var translated))
        {
            throw new InvalidOperationException("在线翻译没有返回结果。");
        }

        return WebUtility.HtmlDecode(translated.GetString() ?? "").Trim();
    }

    private static async Task<string> TranslateDeepLAsync(string text, string from, string to, string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("DeepL 需要 API Key，请先在翻译设置里填写。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api-free.deepl.com/v2/translate");
        request.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + apiKey);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["text"] = text,
            ["target_lang"] = DeepLTarget(to),
            ["source_lang"] = DeepLSource(from),
        });
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("DeepL 翻译失败，请检查 API Key 或额度。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        if (!document.RootElement.TryGetProperty("translations", out var translations)
            || translations.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("DeepL 没有返回译文。");
        }
        return translations[0].GetProperty("text").GetString() ?? "";
    }

    private static async Task<string> TranslateMicrosoftAsync(
        string text,
        string from,
        string to,
        string? apiKey,
        string? region)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Microsoft Translator 需要 API Key，请先在翻译设置里填写。");
        }

        var target = MapLanguage(to);
        var url = "https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to="
                  + Uri.EscapeDataString(target);
        if (!string.IsNullOrWhiteSpace(from) && from != "auto")
        {
            url += "&from=" + Uri.EscapeDataString(MapLanguage(from));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", apiKey);
        if (!string.IsNullOrWhiteSpace(region))
        {
            request.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Region", region);
        }
        var body = JsonSerializer.Serialize(new[] { new { Text = text } });
        request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("Microsoft Translator 翻译失败，请检查 Key、区域或额度。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        if (document.RootElement.GetArrayLength() == 0)
        {
            throw new InvalidOperationException("Microsoft Translator 没有返回译文。");
        }
        return document.RootElement[0].GetProperty("translations")[0].GetProperty("text").GetString() ?? "";
    }

    private static string DeepLSource(string from)
    {
        return string.IsNullOrWhiteSpace(from) || from == "auto" ? "" : MapLanguage(from).ToUpperInvariant();
    }

    private static string DeepLTarget(string to)
    {
        var mapped = MapLanguage(to);
        return mapped.ToUpperInvariant() switch
        {
            "ZH-CN" => "ZH",
            _ => mapped.ToUpperInvariant(),
        };
    }

    private static string MapLanguage(string language)
    {
        return language.ToLowerInvariant() switch
        {
            "zh" or "zh-cn" or "zh-hans" => "zh-CN",
            "zh-tw" or "zh-hant" => "zh-TW",
            "ja" => "ja",
            "ko" => "ko",
            "fr" => "fr",
            "de" => "de",
            "es" => "es",
            "ru" => "ru",
            "en" => "en",
            _ => language,
        };
    }
}
