using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;

// Checks the translations a built mod carries. The game reads them from the DLL, so the DLL is what is checked: the
// loose Resources/Translations.zip can be up to date while the DLL still holds an older copy.
//   1. The archive inside the DLL has exactly the files of the Translations folder the DLL was built from, byte for
//      byte. Development-<lang>.txt files must be there in a development build and must not be in a release build.
//   2. The texts can be loaded: every line is "term=text", no term is given twice, none is empty, every language has
//      exactly the English terms and asks for the same values ({0}, {1} ...), and every %Category/&Term% names a term
//      that exists. The Fallback-<lang>.txt files are compared among themselves, as the mod loads them separately.
// The DLL is only read, never loaded or run. Compare a DLL with the checkout that built it: another checkout may have
// other line endings.
// Usage: dotnet run --project Tests/TranslationResourceChecks -- <mod DLL> <Translations folder> development|release
// Exit code 0 when all is well, 1 with one line for each problem.

namespace TranslationResourceChecks
{
    internal static class Program
    {
        private const string ResourceFile = "SolastaUnfinishedBusiness.Properties.Resources.resources";
        private const string ResourceEntry = "Translations";
        private const string English = "en";

        private static readonly string[] Languages =
            ["de", English, "es", "fr", "it", "ja", "ko", "pt-BR", "ru", "zh-CN"];

        private static readonly Regex Value = new(@"\{(\d+)[^}]*\}", RegexOptions.Compiled);

        // a text naming another term, which TranslatorContext.ResolveTermReferences replaces with that term's text
        private static readonly Regex Reference = new(@"%([A-Za-z]+/&[A-Za-z0-9_]+)%", RegexOptions.Compiled);

        // part of every term's name, and in no text outside a complete reference; two lines run together show it too
        private const string TermNameMark = "/&";

        // The game's own terms that texts refer to. The checker can't read the game's texts, so a new reference to one
        // is added here once its name has been checked in the game.
        private static readonly HashSet<string> GameTerms =
        [
            "Feature/&RelentlessEnduranceTitle",
            "Spell/&DimensionDoorTitle",
            "Spell/&MistyStepTitle",
            "Spell/&SpiderClimbTitle"
        ];

        // Texts that leave out the English one's {0} on purpose, and only that. The three Chinese group descriptions
        // name the group in plain words where the English text lists its members; Gui.Format ignores a value no text
        // asks for.
        private static readonly HashSet<(string language, string term)> MemberListLeftOut =
        [
            ("zh-CN", "Feat/&FeatGroupCreedDescription"),
            ("zh-CN", "Feat/&FeatGroupFightingStyleDescription"),
            ("zh-CN", "Feat/&FeatGroupPlaneMagicDescription")
        ];

        private static readonly List<string> Problems = [];

        private static int Main(string[] args)
        {
            if (args.Length != 3 || args[2] is not ("development" or "release"))
            {
                Console.Error.WriteLine(
                    "Usage: TranslationResourceChecks <mod DLL> <Translations folder> development|release");

                return 2;
            }

            var development = args[2] == "development";

            try
            {
                var packed = ReadArchive(ReadEmbeddedArchive(args[0]));

                CompareFiles(packed, ReadFolder(args[1], development), args[2]);
                CheckTexts(packed);

                // a development build without its own terms means that the build mode didn't reach the archive
                if (development != packed.Keys.Any(IsDevelopmentFile))
                {
                    Problems.Add($"a {args[2]} build {(development ? "has no" : "contains")} Development-*.txt files");
                }

                if (Problems.Count == 0)
                {
                    Console.WriteLine($"{packed.Count} translation files in the {args[2]} build match their source");

                    return 0;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or BadImageFormatException
                                          or UnauthorizedAccessException or ArgumentException)
            {
                Problems.Add(e.Message);
            }

            foreach (var problem in Problems)
            {
                Console.WriteLine($"::error::{args[2]} build: {problem}");
            }

            return 1;
        }

        private static bool IsDevelopmentFile(string path)
        {
            return Path.GetFileName(path).StartsWith("Development-", StringComparison.Ordinal);
        }

        // the Translations.zip bytes in the DLL's compiled Properties/Resources.resx
        private static byte[] ReadEmbeddedArchive(string dll)
        {
            using var stream = File.OpenRead(dll);
            using var image = new PEReader(stream);
            var metadata = image.GetMetadataReader();
            var matches = metadata.ManifestResources
                .Select(metadata.GetManifestResource)
                .Where(x => x.Implementation.IsNil && metadata.GetString(x.Name) == ResourceFile)
                .ToList();

            if (matches.Count != 1)
            {
                throw new InvalidDataException($"{dll} has {matches.Count} resources named {ResourceFile}");
            }

            // each embedded resource is its length in 4 bytes, then its data
            var section = image.GetSectionData(
                image.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + (int)matches[0].Offset);
            var reader = section.GetReader();
            using var resources = new ResourceReader(new MemoryStream(reader.ReadBytes(reader.ReadInt32())));

            // GetResourceData gives the stored bytes without creating any object
            resources.GetResourceData(ResourceEntry, out var type, out var data);

            if (type != "ResourceTypeCode.ByteArray")
            {
                throw new InvalidDataException($"the resource {ResourceEntry} is a {type}, not a byte array");
            }

            var length = BitConverter.ToInt32(data, 0);

            if (length != data.Length - 4)
            {
                throw new InvalidDataException($"the resource {ResourceEntry} is cut short");
            }

            return data[4..];
        }

        private static SortedDictionary<string, byte[]> ReadArchive(byte[] archive)
        {
            var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);

            foreach (var entry in zip.Entries)
            {
                var path = entry.FullName;

                if (path.EndsWith('/'))
                {
                    continue;
                }

                if (path.StartsWith('/') || path.Contains('\\') || path.Contains(':') ||
                    path.Split('/').Any(x => x is "" or "." or ".."))
                {
                    Problems.Add($"unsafe path {path}");
                    continue;
                }

                if (!seen.Add(path))
                {
                    Problems.Add($"{path} is packed twice");
                    continue;
                }

                using var data = entry.Open();
                using var copy = new MemoryStream();

                data.CopyTo(copy);
                files.Add(path, copy.ToArray());
            }

            return files;
        }

        private static SortedDictionary<string, byte[]> ReadFolder(string folder, bool development)
        {
            var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);

            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (development || !IsDevelopmentFile(file))
                {
                    files.Add(Path.GetRelativePath(folder, file).Replace('\\', '/'), File.ReadAllBytes(file));
                }
            }

            return files;
        }

        private static void CompareFiles(
            SortedDictionary<string, byte[]> packed, SortedDictionary<string, byte[]> source, string mode)
        {
            Problems.AddRange(source.Keys.Except(packed.Keys).Select(x => $"{x} is missing from the DLL"));
            Problems.AddRange(packed.Keys.Except(source.Keys).Select(x => $"{x} is not a {mode} source file"));
            Problems.AddRange(packed
                .Where(x => source.TryGetValue(x.Key, out var bytes) && !bytes.AsSpan().SequenceEqual(x.Value))
                .Select(x => $"{x.Key} differs from its source file"));
        }

        private static void CheckTexts(SortedDictionary<string, byte[]> files)
        {
            var terms = Languages.ToDictionary(x => x, x => ReadTerms(files, x, false));
            var fallbackTerms = Languages.ToDictionary(x => x, x => ReadTerms(files, x, true));

            CheckTexts(terms, terms[English]);
            CheckTexts(fallbackTerms, terms[English]);

            // a fallback is only for a term nothing else has a text for
            Problems.AddRange(fallbackTerms[English].Keys.Intersect(terms[English].Keys)
                .Select(x => $"the fallback term {x} already has a text"));
        }

        // compares one set of terms in every language with its English texts; references may name any term of the mod's
        // ordinary files (known) or one of the game's
        private static void CheckTexts(
            Dictionary<string, Dictionary<string, string>> terms, Dictionary<string, string> known)
        {
            var english = terms[English];

            foreach (var language in Languages)
            {
                var own = terms[language];

                Problems.AddRange(english.Keys.Except(own.Keys).Select(x => $"{language} has no text for {x}"));
                Problems.AddRange(own.Keys.Except(english.Keys).Select(x => $"{language} has the unused term {x}"));

                foreach (var (term, text) in own)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        Problems.Add($"{language} has an empty text for {term}");
                    }

                    if (english.TryGetValue(term, out var reference))
                    {
                        var expected = Values(reference);

                        if (MemberListLeftOut.Contains((language, term)))
                        {
                            expected.Remove("0");
                        }

                        if (!Values(text).SetEquals(expected))
                        {
                            Problems.Add($"{language} asks for other values than English in {term}: {text}");
                        }
                    }

                    Problems.AddRange(Reference.Matches(text)
                        .Select(x => x.Groups[1].Value)
                        .Where(x => !known.ContainsKey(x) && !GameTerms.Contains(x))
                        .Select(x => $"{language} refers to the unknown term {x} in {term}"));

                    if (Reference.Replace(text, string.Empty).Contains(TermNameMark))
                    {
                        Problems.Add($"{language} has part of a term's name in the text of {term}: {text}");
                    }
                }
            }
        }

        private static HashSet<string> Values(string text)
        {
            return [.. Value.Matches(text).Select(x => x.Groups[1].Value)];
        }

        // reads a language's ordinary files, or its fallback file, the way TranslatorContext.GetTermsDict does: line by
        // line, split at the first '='
        private static Dictionary<string, string> ReadTerms(
            SortedDictionary<string, byte[]> files, string language, bool fallback)
        {
            var terms = new Dictionary<string, string>();

            foreach (var (path, bytes) in files)
            {
                if (!path.StartsWith($"{language}/", StringComparison.Ordinal) ||
                    !path.EndsWith($"{language}.txt", StringComparison.Ordinal) ||
                    path == $"{language}/Fallback-{language}.txt" != fallback)
                {
                    continue;
                }

                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true));

                for (var number = 1; reader.ReadLine() is { } line; number++)
                {
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    var split = line.Split('=', 2);

                    if (split.Length != 2)
                    {
                        Problems.Add($"{path}:{number} is not term=text");
                    }
                    else if (!terms.TryAdd(split[0], split[1]))
                    {
                        Problems.Add($"{path}:{number} gives {split[0]} a second time");
                    }
                }
            }

            return terms;
        }
    }
}
