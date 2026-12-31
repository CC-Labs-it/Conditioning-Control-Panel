using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Handles loading, saving, and exporting session files (.session.json)
    /// </summary>
    public class SessionFileService
    {
        private readonly string? _customSessionsFolderOverride;
        private readonly string? _builtInSessionsFolderOverride;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };

        /// <summary>
        /// Path to custom sessions folder in AppData
        /// </summary>
        public static string CustomSessionsFolder
        {
            get
            {
                return Path.Combine(CorePaths.LegacyRoamingData, "CustomSessions");
            }
        }

        /// <summary>
        /// Path to built-in sessions in app assets
        /// </summary>
        public static string BuiltInSessionsFolder
        {
            get
            {
                var appDir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(appDir, "assets", "sessions");
            }
        }

        public SessionFileService()
        {
        }

        /// <summary>
        /// Creates a service with immutable per-instance storage folders.
        /// </summary>
        public SessionFileService(string customSessionsFolder, string builtInSessionsFolder)
        {
            _customSessionsFolderOverride = ValidateFolderOverride(customSessionsFolder, nameof(customSessionsFolder));
            _builtInSessionsFolderOverride = ValidateFolderOverride(builtInSessionsFolder, nameof(builtInSessionsFolder));
        }

        internal string CustomSessionsPath => _customSessionsFolderOverride ?? CustomSessionsFolder;
        private string BuiltInSessionsPath => _builtInSessionsFolderOverride ?? BuiltInSessionsFolder;

        private static string ValidateFolderOverride(string? folder, string parameterName)
        {
            if (folder == null)
                throw new ArgumentNullException(parameterName);

            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("Folder path cannot be empty.", parameterName);

            return Path.GetFullPath(folder);
        }

        /// <summary>
        /// Ensure the custom sessions folder exists
        /// </summary>
        public void EnsureCustomFolderExists()
        {
            if (!Directory.Exists(CustomSessionsPath))
            {
                Directory.CreateDirectory(CustomSessionsPath);
            }
        }

        /// <summary>
        /// Export a session to a .session.json file
        /// </summary>
        public void ExportSession(SessionDefinition session, string filePath)
        {
            var json = JsonSerializer.Serialize(session, JsonOptions);
            File.WriteAllText(filePath, json);
        }

        /// <summary>
        /// Export a Session object to a .session.json file for someone else (the Export button, the catalogue share).
        /// Row B53: a rooted local path (the corner GIF's) is left out, so the file carries no Windows account name;
        /// the member's own saved session (<see cref="SaveCustomSession"/>) keeps its path.
        /// </summary>
        public void ExportSession(Session session, string filePath)
        {
            var definition = SessionDefinition.FromSession(session);
            File.WriteAllText(filePath, WithoutLocalPaths(JsonSerializer.Serialize(definition, JsonOptions)));
        }

        /// <summary>
        /// Row B53 (files review FL5, finding N4): a session that leaves this PC drops every rooted path it carries
        /// (the corner GIF's <c>cornerGifPath</c> and the <c>filePath</c> of a timeline event), as the Linux cloud
        /// backup does (<see cref="CloudSettingsBackup.IsRootedPath"/>); relative names stay. Keys match
        /// in any case. Returns the JSON unchanged when it does not parse.
        /// </summary>
        public static string WithoutLocalPaths(string json)
        {
            System.Text.Json.Nodes.JsonNode? root;
            try { root = System.Text.Json.Nodes.JsonNode.Parse(json); }
            catch (JsonException) { return json; }
            if (root is not System.Text.Json.Nodes.JsonObject session) return json;
            BlankRooted(Child(session, "settings") as System.Text.Json.Nodes.JsonObject, "cornerGifPath");
            if (Child(session, "timelineEvents") is System.Text.Json.Nodes.JsonArray events)
                foreach (var evt in events)
                    if (evt is System.Text.Json.Nodes.JsonObject e)
                        BlankRooted(Child(e, "settings") as System.Text.Json.Nodes.JsonObject, "filePath");
            return session.ToJsonString(JsonOptions);
        }

        private static System.Text.Json.Nodes.JsonNode? Child(System.Text.Json.Nodes.JsonObject o, string name)
            => o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

        private static void BlankRooted(System.Text.Json.Nodes.JsonObject? o, string name)
        {
            if (o == null) return;
            foreach (var key in o.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList())
                if (o[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var path) && CloudSettingsBackup.IsRootedPath(path))
                    o[key] = "";
        }

        /// <summary>
        /// A session from somebody else (a dropped file, the catalogue) can name a file on another computer
        /// (<c>\\host\x.gif</c>). Only asking whether it exists makes Windows contact that computer and offer it the
        /// member's Windows sign-in, so such names go before anything reads them.
        /// </summary>
        public static void DropNetworkPaths(SessionDefinition session)
        {
            if (session.Settings is { } settings && IsNetworkPath(settings.CornerGifPath)) settings.CornerGifPath = "";
            foreach (var evt in session.TimelineEvents ?? new())
                if (evt?.Settings != null && IsNetworkPath(evt.GetSetting<string>("filePath", ""))) evt.SetSetting("filePath", "");
        }

        /// <summary>Two leading slashes of either kind, or the \??\ spelling of the same.</summary>
        internal static bool IsNetworkPath(string? path) =>
            path?.Trim() is { Length: > 1 } p && (p[0] is '\\' or '/') && (p[1] is '\\' or '/' or '?');

        /// <summary>
        /// Import a session from a .session.json file.
        /// Uses the file name as the session name (without .session.json extension).
        /// </summary>
        public SessionDefinition? ImportSession(string filePath)
        {
            if (!File.Exists(filePath))
                return null;

            try
            {
                var json = File.ReadAllText(filePath);
                var session = JsonSerializer.Deserialize<SessionDefinition>(json, JsonOptions);
                if (session != null)
                {
                    session.Source = SessionSource.Imported;
                    session.SourceFilePath = filePath;

                    // Use file name as session name only if the JSON didn't provide one
                    if (string.IsNullOrWhiteSpace(session.Name))
                    {
                        var fileName = Path.GetFileNameWithoutExtension(filePath);
                        if (fileName.EndsWith(".session", StringComparison.OrdinalIgnoreCase))
                        {
                            fileName = fileName[..^8]; // Remove ".session"
                        }

                        session.Name = fileName;
                    }
                }
                return session;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Validate a session file before importing
        /// </summary>
        public bool ValidateSessionFile(string filePath, out string errorMessage)
        {
            errorMessage = "";

            if (!File.Exists(filePath))
            {
                errorMessage = "File not found";
                return false;
            }

            if (!filePath.EndsWith(".session.json", StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "File must be a .session.json file";
                return false;
            }

            try
            {
                var json = File.ReadAllText(filePath);
                var session = JsonSerializer.Deserialize<SessionDefinition>(json, JsonOptions);

                if (session == null)
                {
                    errorMessage = "Failed to parse session file";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(session.Id))
                {
                    errorMessage = "Session must have an ID";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(session.Name))
                {
                    errorMessage = "Session must have a name";
                    return false;
                }

                if (session.DurationMinutes <= 0)
                {
                    errorMessage = "Session duration must be greater than 0";
                    return false;
                }

                return true;
            }
            catch (JsonException ex)
            {
                errorMessage = $"Invalid JSON: {ex.Message}";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"Error reading file: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Load all custom sessions from the CustomSessions folder
        /// </summary>
        public List<SessionDefinition> LoadCustomSessions()
        {
            EnsureCustomFolderExists();
            var sessions = new List<SessionDefinition>();

            foreach (var file in Directory.GetFiles(CustomSessionsPath, "*.session.json"))
            {
                var session = ImportSession(file);
                if (session != null)
                {
                    session.Source = SessionSource.Custom;
                    session.SourceFilePath = file;
                    sessions.Add(session);
                }
            }

            return sessions;
        }

        /// <summary>
        /// Load all built-in sessions from the Assets folder
        /// </summary>
        public List<SessionDefinition> LoadBuiltInSessions()
        {
            var sessions = new List<SessionDefinition>();

            if (!Directory.Exists(BuiltInSessionsPath))
                return sessions;

            foreach (var file in Directory.GetFiles(BuiltInSessionsPath, "*.session.json"))
            {
                var session = ImportSession(file);
                if (session != null)
                {
                    session.Source = SessionSource.BuiltIn;
                    session.SourceFilePath = file;
                    sessions.Add(session);
                }
            }

            return sessions;
        }

        /// <summary>
        /// Save a custom session to the CustomSessions folder
        /// </summary>
        public string SaveCustomSession(SessionDefinition session)
        {
            EnsureCustomFolderExists();
            session.Source = SessionSource.Custom;

            // Use existing file path if set and valid, otherwise create new path
            string filePath;
            if (!string.IsNullOrEmpty(session.SourceFilePath) && File.Exists(session.SourceFilePath))
            {
                filePath = session.SourceFilePath;
            }
            else
            {
                var fileName = SanitizeFileName(session.Id) + ".session.json";
                filePath = Path.Combine(CustomSessionsPath, fileName);
                session.SourceFilePath = filePath;
            }

            ExportSession(session, filePath);

            return filePath;
        }

        /// <summary>
        /// Copy an imported session to the CustomSessions folder
        /// </summary>
        public string CopyToCustomSessions(string importedFilePath, SessionDefinition session)
        {
            EnsureCustomFolderExists();

            var fileName = SanitizeFileName(session.Id) + ".session.json";
            var destPath = Path.Combine(CustomSessionsPath, fileName);

            // Handle duplicate filenames
            var counter = 1;
            while (File.Exists(destPath))
            {
                fileName = $"{SanitizeFileName(session.Id)}_{counter}.session.json";
                destPath = Path.Combine(CustomSessionsPath, fileName);
                counter++;
            }

            // Copy and update source
            session.Source = SessionSource.Custom;
            session.SourceFilePath = destPath;
            ExportSession(session, destPath);

            return destPath;
        }

        /// <summary>
        /// Delete a custom session file
        /// </summary>
        public bool DeleteCustomSession(string filePath)
        {
            if (!File.Exists(filePath))
                return false;

            // Only allow deleting from custom folder for safety
            if (!LocalFileSafety.IsPlainChild(CustomSessionsPath, filePath))
                return false;

            try
            {
                File.Delete(filePath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Get a safe filename from session ID
        /// </summary>
        private static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return string.Join("_", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// Get the default export filename for a session
        /// </summary>
        public static string GetExportFileName(Session session)
        {
            return SanitizeFileName(session.Name.Replace(" ", "_").ToLowerInvariant()) + ".session.json";
        }
    }
}
