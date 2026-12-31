using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// What this PC already took from the catalogue: a shared id and where it landed (a preset's own id, the file of a
    /// session or an enhancement). One small file beside the settings and never part of them, so it does not travel to
    /// another PC where nothing was added. An entry whose thing is gone is forgotten when it is next asked for.
    /// </summary>
    public sealed class CatalogueAdded
    {
        public const string FileName = "catalogue_added.json";
        private readonly string _path;
        private Dictionary<string, string>? _known;

        public CatalogueAdded(string? path = null) => _path = path ?? Path.Combine(CorePaths.UserData, FileName);

        private static string Key(CatalogueKind kind, string id) => CatalogueBrowse.KeyOf(kind) + "/" + id;

        private Dictionary<string, string> Known
        {
            get
            {
                if (_known != null) return _known;
                try
                {
                    if (File.Exists(_path) && JsonConvert.DeserializeObject<Dictionary<string, string?>>(File.ReadAllText(_path)) is { } read)
                        return _known = read.Where(e => !string.IsNullOrEmpty(e.Value)).ToDictionary(e => e.Key, e => e.Value!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    Log.Information("[Catalogue] The list of added items could not be read: {Error}", ex.Message);
                }
                return _known = new Dictionary<string, string>();
            }
        }

        /// <summary>Where the item landed, or null when it was never added or is no longer there.</summary>
        /// <param name="stillThere">Asked with the remembered place.</param>
        public string? Find(CatalogueKind kind, string id, Func<string, bool> stillThere)
        {
            if (!Known.TryGetValue(Key(kind, id), out var place)) return null;
            if (stillThere(place)) return place;
            Known.Remove(Key(kind, id));
            Save();
            return null;
        }

        public void Remember(CatalogueKind kind, string id, string place)
        {
            Known[Key(kind, id)] = place;
            Save();
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var part = _path + ".tmp";
                File.WriteAllText(part, JsonConvert.SerializeObject(Known, Formatting.Indented));
                File.Move(part, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Information("[Catalogue] The list of added items could not be kept: {Error}", ex.Message);
            }
        }
    }
}
