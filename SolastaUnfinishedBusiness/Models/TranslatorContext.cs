using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using I2.Loc;
using JetBrains.Annotations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

internal struct LanguageEntry
{
    public string Code;
    public string Text;
    public string Directory;
    [UsedImplicitly] public string SourceCode;
}

internal static class TranslatorContext
{
    private const string UnofficialLanguagesFolderPrefix = "UnofficialTranslations/";

    internal const string English = "en";

    internal static readonly string[] AvailableLanguages =
    [
        "de", "en", "es", "fr", "ja", "it", "ko", "pt", "ru", "zh-CN"
    ];

    internal static readonly List<LanguageEntry> Languages = [];

    private static readonly Regex RegexHasCJK = new(@"\p{IsCJKUnifiedIdeographs}", RegexOptions.Compiled);

    /// <summary>
    ///     Maps unofficial language codes to official language codes.
    /// </summary>
    private static Dictionary<string, string> SourceCodeCache { get; } = new();

    public static bool IsCJKChar(char c)
    {
        return c >= 0x4E00 && c <= 0x9FA5;
    }

    public static bool HasCJKChar(string s)
    {
        return s.Length > 0 && RegexHasCJK.IsMatch(s);
    }

    public static bool HasCJKCharQuick(string s)
    {
        return s.Length > 0 && IsCJKChar(s[0]);
    }

    internal static void EarlyLoad()
    {
        if (Main.Settings.DisableUnofficialTranslations)
        {
            Main.Info("Unofficial translations support disabled.");

            return;
        }

        if (!Directory.Exists(Path.Combine(Main.ModFolder, UnofficialLanguagesFolderPrefix)))
        {
            Main.Error("Unofficial translations not found.");

            return;
        }

        LoadCustomLanguages();
        LoadCustomTerms();

        // LOAD CUSTOM FONTS

        var allFonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();

        // JAPANESE

        var fullFilename = Path.Combine(Main.ModFolder, $"{UnofficialLanguagesFolderPrefix}JapaneseHanSans.unity3d");

        if (!File.Exists(fullFilename))
        {
            Main.Error($"Loading the font bundle {fullFilename}.");
        }
        else
        {
            var fontBundle = AssetBundle.LoadFromFile(fullFilename);

            AddFont("NotoSansJP-Light SDF", fontBundle, allFonts, "Noto-Light SDF", "Noto-Thin SDF");
            AddFont("NotoSansJP-Regular SDF", fontBundle, allFonts, "Noto-Regular SDF", "LiberationSans SDF");
            AddFont("NotoSansJP-Bold SDF", fontBundle, allFonts, "Noto-Bold SDF");
        }

        // KOREAN

        fullFilename = Path.Combine(Main.ModFolder, $"{UnofficialLanguagesFolderPrefix}KoreanHanSans.unity3d");

        if (!File.Exists(fullFilename))
        {
            Main.Error($"Loading the font bundle {fullFilename}.");
        }
        else
        {
            var fontBundle = AssetBundle.LoadFromFile(fullFilename);

            AddFont("SourceHanSansK-Light SDF", fontBundle, allFonts, "Noto-Light SDF", "Noto-Thin SDF");
            AddFont("SourceHanSansK-Regular SDF", fontBundle, allFonts, "Noto-Regular SDF", "LiberationSans SDF");
            AddFont("SourceHanSansK-Bold SDF", fontBundle, allFonts, "Noto-Bold SDF");
        }
    }

    private static void LoadCustomLanguages()
    {
        var cultureInfos = CultureInfo.GetCultures(CultureTypes.AllCultures);
        var directories = ModPayloadStore.ResourceDirectories(Main.ModFolder, Main.UserFolder,
            UnofficialLanguagesFolderPrefix);

        foreach (var directory in directories)
        {
            var code = directory.Name;
            var cultureInfo = cultureInfos.FirstOrDefault(o => o.Name == code);

            if (File.Exists($"{directory.FullName}/info.json"))
            {
                var info = JsonConvert.DeserializeObject<JObject>(File.ReadAllText($"{directory.FullName}/info.json"));
                var sourceCode = info["SourceCode"]?.ToString() ?? string.Empty;

                if (!string.IsNullOrEmpty(sourceCode))
                {
                    SourceCodeCache.Add(code, sourceCode);
                }

                Languages.Add(new LanguageEntry
                {
                    Code = code,
                    Text = info["NativeName"]!.ToString(),
                    Directory = directory.FullName,
                    SourceCode = sourceCode
                });

                Main.Info($"Language {code} detected.");
            }
            else if (cultureInfo != null)
            {
                if (LocalizationManager.HasLanguage(cultureInfo.DisplayName))
                {
                    Main.Error($"Language {code} from {directory.Name} already in game.");
                }
                else
                {
                    Languages.Add(new LanguageEntry
                    {
                        Code = code,
                        Text = cultureInfo.TextInfo.ToTitleCase(cultureInfo.NativeName),
                        Directory = directory.FullName
                    });

                    Main.Info($"Language {code} detected.");
                }
            }
            else
            {
                Main.Error($"Language {code} illegal!");
            }
        }
    }

    private static void LoadCustomTerms()
    {
        var languageSourceData = LocalizationManager.Sources[0];

        // load new language terms
        foreach (var language in Languages)
        {
            // add language
            languageSourceData.AddLanguage(language.Text, language.Code);

            var languageIndex = languageSourceData.GetLanguageIndex(language.Text);

            // add terms
            var directoryInfo = new DirectoryInfo(language.Directory);
            var files = directoryInfo.GetFiles("*.txt");
            var separator = new[] { '=' };

            foreach (var file in files)
            {
                using var sr = new StreamReader(file.FullName);

                while (sr.ReadLine() is { } line)
                {
                    if (string.IsNullOrEmpty(line))
                    {
                        continue;
                    }

                    try
                    {
                        var split = line.Split(separator, 2);
                        var term = split[0];
                        var text = split[1];

                        languageSourceData.AddTerm(term).Languages[languageIndex] = WithModName(text);
                    }
                    catch
                    {
                        Main.Error($"Skipping line [{line}] in file [{file.FullName}]");
                    }
                }
            }
        }
    }

    private static void AddFont(
        string fontName,
        AssetBundle fontBundle,
        IEnumerable<TMP_FontAsset> allFonts,
        params string[] fontsToAppend)
    {
        var modFontAsset = fontBundle.LoadAsset<TMP_FontAsset>($"{fontName}.asset");

        if (!modFontAsset)
        {
            Main.Error($"Font asset {fontName} not found.");

            return;
        }

        foreach (var tmpFontAsset in allFonts.Where(x => fontsToAppend.Contains(x.name)))
        {
            tmpFontAsset.fallbackFontAssetTable.Add(modFontAsset);

            Main.Info($"Font asset {fontName} loaded.");
        }
    }

    // translation texts write the mod's name as this marker, so it always matches Info.json's display name
    private const string ModNameMarker = "%ModName%";

    private static string WithModName(string text)
    {
        return text.Contains(ModNameMarker) ? text.Replace(ModNameMarker, Main.ModName) : text;
    }

    // A translation text can name another term as %Category/&TermName% (e.g. %Feat/&FeatGroupOrcishFuryTitle% or the
    // game's own %Feature/&RelentlessEnduranceTitle%); once every mod term is loaded, the marker is replaced with that
    // term's text in the current language, so a name is written once and every text using it stays in step, in every
    // language. One level only: a marker inside the referenced text is not resolved again. An unknown term is
    // reported and its marker left in place.
    private static readonly Regex TermReferenceMarker = new(@"%([A-Za-z]+/&[A-Za-z0-9_]+)%", RegexOptions.Compiled);

    private static void ResolveTermReferences(
        LanguageSourceData languageSourceData,
        int languageIndex,
        IEnumerable<string> terms)
    {
        var englishIndex = languageSourceData.GetLanguageIndexFromCode(English);
        var resolved = new Dictionary<string, string>();

        foreach (var term in terms)
        {
            var termData = languageSourceData.GetTermData(term);
            var text = termData?.Languages[languageIndex];

            if (text == null || !TermReferenceMarker.IsMatch(text))
            {
                continue;
            }

            resolved[term] = TermReferenceMarker.Replace(text, match =>
            {
                var referenced = languageSourceData.GetTermData(match.Groups[1].Value);
                var referencedText = referenced?.Languages[languageIndex];

                // a game term with no text in this language falls back to its English text, as the game does
                if (string.IsNullOrEmpty(referencedText) && referenced != null && englishIndex >= 0)
                {
                    referencedText = referenced.Languages[englishIndex];
                }

                if (!string.IsNullOrEmpty(referencedText))
                {
                    return referencedText;
                }

                Main.Error($"term {term} refers to unknown term {match.Groups[1].Value}");

                return match.Value;
            });
        }

        // written after the pass, so every reference reads the texts as loaded, whatever the order
        foreach (var pair in resolved)
        {
            languageSourceData.GetTermData(pair.Key).Languages[languageIndex] = pair.Value;
        }
    }

    private static bool IsModTerm(string fullName, string languageCode)
    {
        return fullName.StartsWith(languageCode) && fullName.EndsWith($"{languageCode}.txt") &&
               !IsFallbackTerm(fullName, languageCode);
    }

    // texts for terms the game itself asks for but has no text of its own for; see LoadFallbackTerms
    private static bool IsFallbackTerm(string fullName, string languageCode)
    {
        return fullName == $"{languageCode}/Fallback-{languageCode}.txt";
    }

    private static bool IsFixedTerm(string fullName, string languageCode)
    {
        return fullName == $"Fixes-{languageCode}.txt";
    }

    [UsedImplicitly]
    internal static IEnumerable<string> GetTranslations(string languageCode, Func<string, string, bool> validate)
    {
        using var zipStream = new MemoryStream(Properties.Resources.Translations);
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);

        foreach (var entry in zip.Entries.Where(x => validate(x.FullName, languageCode)))
        {
            using var dataStream = entry.Open();
            using var data = new StreamReader(dataStream);

            while (!data.EndOfStream)
            {
                yield return data.ReadLine();
            }
        }
    }

    // every English mod term with its text, whatever language is loaded
    internal static Dictionary<string, string> GetEnglishTerms()
    {
        return GetTermsDict(English, IsModTerm);
    }

    // The mod's English texts and its corrections of the game's. Kept, as sorting asks for thousands of them.
    private static readonly Lazy<Dictionary<string, string>> EnglishTexts = new(() =>
    {
        var texts = GetEnglishTerms();

        foreach (var pair in GetTermsDict(English, IsFixedTerm))
        {
            texts[pair.Key] = pair.Value;
        }

        return texts;
    });

    // The English text of a term, the same on every computer whatever language is loaded there. The mod's own files come
    // first: only a game that runs in English has them in the game's English texts too. Null for a text that isn't a term.
    [CanBeNull]
    internal static string GetEnglishText([CanBeNull] string term)
    {
        if (string.IsNullOrEmpty(term) || !term.Contains("/&"))
        {
            return null;
        }

        if (EnglishTexts.Value.TryGetValue(term, out var text))
        {
            return text;
        }

        var source = LocalizationManager.Sources[0];
        var index = source.GetLanguageIndexFromCode(English);

        return index < 0 ? null : source.GetTermData(term)?.Languages[index];
    }

    // English mod terms whose text contains the given marker, e.g. "Requires Restart" on settings labels
    internal static HashSet<string> GetEnglishTermsContaining(string marker)
    {
        return
        [
            .. GetTermsDict(English, IsModTerm)
                .Where(x => x.Value.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(x => x.Key)
        ];
    }

    private static Dictionary<string, string> GetTermsDict(
        string languageCode,
        Func<string, string, bool> validate)
    {
        var result = new Dictionary<string, string>();
        var separator = new[] { '=' };

        if (SourceCodeCache.TryGetValue(languageCode, out var sourceCode))
        {
            // if has source language, use it
            languageCode = sourceCode;
        }

        foreach (var line in GetTranslations(languageCode, validate))
        {
            if (string.IsNullOrEmpty(line))
            {
                continue;
            }

            var split = line.Split(separator, 2);

            if (split.Length != 2)
            {
                Main.Error($"cannot parse line {line}");
                continue;
            }

            var term = split[0];
            var text = split[1];

            if (result.ContainsKey(term))
            {
                Main.Error($"duplicate term {term}");
            }
            else
            {
                result.Add(term, text);
            }
        }

        return result;
    }

    internal static void Load()
    {
        var languageCode = LocalizationManager.CurrentLanguageCode;

        var englishTerms = GetTermsDict(English, IsModTerm);
        var currentLanguageTerms = languageCode != English ? GetTermsDict(languageCode, IsModTerm) : englishTerms;
        var fixedTerms = GetTermsDict(languageCode, IsFixedTerm);

        var languageSourceData = LocalizationManager.Sources[0];
        var languageIndex = languageSourceData.GetLanguageIndex(LocalizationManager.CurrentLanguage);

        // loads mod translations
        // we loop on default EN terms collection as this is the one to be trusted
        var lineCount = 0;

        foreach (var term in englishTerms.Keys)
        {
            // if we find a translated term them we use it otherwise fall back to EN default
            if (!currentLanguageTerms.TryGetValue(term, out var text))
            {
                text = englishTerms[term];
            }

            AddTerm(term, text);

            lineCount++;
        }

        Main.Info($"{lineCount} {languageCode} translation terms loaded of {currentLanguageTerms.Count} provided.");

        // loads official translations fixes
        lineCount = 0;

        foreach (var term in fixedTerms.Keys)
        {
            var text = fixedTerms[term];

            AddTerm(term, text);

            lineCount++;
        }

        Main.Info($"{lineCount} {languageCode} translation fixes loaded.");

        var fallbackTerms = LoadFallbackTerms();

        Main.Info($"{fallbackTerms.Count} {languageCode} texts supplied for terms the game has no text for.");

        // replaces %Category/&TermName% markers now that every mod term is in the language source
        ResolveTermReferences(languageSourceData, languageIndex,
            englishTerms.Keys.Concat(fixedTerms.Keys).Concat(fallbackTerms));

        // creates a report on missing terms
        if (languageCode == English)
        {
            return;
        }

        var termsToAdd = englishTerms.Keys.Except(currentLanguageTerms.Keys).ToArray();

        if (termsToAdd.Length != 0)
        {
            Main.Info("ADD THESE TERMS:");

            foreach (var term in termsToAdd)
            {
                Main.Info($"{term} is missing from {languageCode} translation assets");
            }
        }

        var termsToDelete = currentLanguageTerms.Keys.Except(englishTerms.Keys);

        if (!termsToDelete.Any())
        {
            return;
        }

        Main.Info("DELETE THESE TERMS:");

        foreach (var term in currentLanguageTerms.Keys.Except(englishTerms.Keys))
        {
            Main.Info($"{term} must be deleted from {languageCode} translation assets");
        }

        return;

        // Fills in the terms the game would show as raw keys, such as "Message/&NetworkRegion_hk_Title". Runs last and
        // only where the loaded language has no text yet, so a text of the game, of an unofficial translation or of the
        // mod always stays. Returns the terms it supplied.
        List<string> LoadFallbackTerms()
        {
            var supplied = new List<string>();
            var currentTexts = GetTermsDict(languageCode, IsFallbackTerm);

            foreach (var pair in GetTermsDict(English, IsFallbackTerm))
            {
                if (!string.IsNullOrEmpty(languageSourceData.GetTermData(pair.Key)?.Languages[languageIndex]))
                {
                    continue;
                }

                AddTerm(pair.Key, currentTexts.TryGetValue(pair.Key, out var text) ? text : pair.Value);
                supplied.Add(pair.Key);
            }

            return supplied;
        }

        void AddTerm(string term, string text)
        {
            text = WithModName(text);

            var termData = languageSourceData.GetTermData(term);

            if (termData?.Languages[languageIndex] != null)
            {
                // ReSharper disable once InvocationIsSkipped
                Main.Log($"term {term} overwritten with text {text}");
                termData.Languages[languageIndex] = text;
            }
            else
            {
                languageSourceData.AddTerm(term).Languages[languageIndex] = text;
            }
        }
    }

    internal static bool HasTranslation(string term)
    {
        return LocalizationManager.Sources[0].ContainsTerm(term);
    }
}
