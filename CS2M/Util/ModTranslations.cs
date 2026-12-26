using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Colossal.Json;
using Colossal.Localization;
using Game.SceneFlow;

namespace CS2M.Util
{
    /// <summary>
    ///     Gives the game the mod's own texts (lang/*.json, embedded in the assembly), so the menus have
    ///     labels without I18n EveryWhere. Languages without a translation get the English texts.
    /// </summary>
    internal static class ModTranslations
    {
        private const string ResourcePrefix = "CS2M.lang.";
        private const string ResourceSuffix = ".json";
        private const string FallbackLocale = "en-US";

        private static readonly List<KeyValuePair<string, MemorySource>> Added =
            new List<KeyValuePair<string, MemorySource>>();

        internal static void Load()
        {
            try
            {
                Dictionary<string, Dictionary<string, string>> texts = ReadAll();
                if (!texts.TryGetValue(FallbackLocale, out Dictionary<string, string> english))
                {
                    Log.Warn("The English texts are missing from the mod, menus may be blank");
                    return;
                }

                LocalizationManager manager = GameManager.instance.localizationManager;
                foreach (string locale in manager.GetSupportedLocales().Union(new[] { FallbackLocale }))
                {
                    // English first, so a text that isn't translated yet doesn't show up blank
                    var entries = new Dictionary<string, string>(english);
                    if (locale != FallbackLocale && texts.TryGetValue(locale, out Dictionary<string, string> translated))
                    {
                        foreach (KeyValuePair<string, string> entry in translated)
                        {
                            entries[entry.Key] = entry.Value;
                        }
                    }

                    var source = new MemorySource(entries);
                    manager.AddSource(locale, source);
                    Added.Add(new KeyValuePair<string, MemorySource>(locale, source));
                }

                Log.Info($"Loaded {english.Count} texts for {Added.Count} languages ({texts.Count} translated)");
            }
            catch (Exception e)
            {
                // Missing labels must not stop the mod from loading
                Log.Warn($"Could not load the mod's texts: {e}");
            }
        }

        internal static void Unload()
        {
            foreach (KeyValuePair<string, MemorySource> entry in Added)
            {
                GameManager.instance?.localizationManager?.RemoveSource(entry.Key, entry.Value);
            }

            Added.Clear();
        }

        private static Dictionary<string, Dictionary<string, string>> ReadAll()
        {
            var texts = new Dictionary<string, Dictionary<string, string>>();
            Assembly assembly = Assembly.GetExecutingAssembly();
            foreach (string resource in assembly.GetManifestResourceNames())
            {
                if (!resource.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                    !resource.EndsWith(ResourceSuffix, StringComparison.Ordinal))
                {
                    continue;
                }

                string locale = resource.Substring(ResourcePrefix.Length,
                    resource.Length - ResourcePrefix.Length - ResourceSuffix.Length);
                using (var reader = new StreamReader(assembly.GetManifestResourceStream(resource)))
                {
                    texts[locale] = JSON.Load(reader.ReadToEnd()).Make<Dictionary<string, string>>();
                }
            }

            return texts;
        }
    }
}
