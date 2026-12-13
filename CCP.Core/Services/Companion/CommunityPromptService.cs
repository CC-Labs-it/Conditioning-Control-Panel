using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using ConditioningControlPanel.Services.Moderation;
using Serilog;
using ConditioningControlPanel.Models;
using Newtonsoft.Json;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// Manages community-created AI personality prompts.
    /// Handles downloading, installing, activating, and sharing prompts.
    /// </summary>
    public class CommunityPromptService : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly string _promptsFolder;
        private readonly string _manifestCachePath;
        private List<CommunityPromptManifestEntry> _availablePrompts = new();
        private bool _disposed;
        private readonly bool _ownsHttpClient;
        private readonly Func<IPromptValidator?> _validatorProvider;
        public event EventHandler<int>? ValidationAdvisory;

        // Server endpoint for prompts manifest
        private const string PromptsManifestUrl = "https://codebambi-proxy.vercel.app/prompts/manifest";
        private const string PromptsDownloadUrl = "https://codebambi-proxy.vercel.app/prompts";

        // Events
        public event EventHandler<CommunityPrompt>? PromptInstalled;
        public event EventHandler<CommunityPrompt>? PromptActivated;
        public event EventHandler<string>? PromptRemoved;
        public event EventHandler<Exception>? Error;

        /// <summary>
        /// Gets the list of installed prompt IDs.
        /// </summary>
        public IReadOnlyList<string> InstalledPromptIds =>
            CoreSettings.Current?.InstalledCommunityPromptIds ?? new List<string>();

        /// <summary>
        /// Gets the currently active community prompt ID (null = using built-in).
        /// </summary>
        public string? ActivePromptId => CoreSettings.Current?.ActiveCommunityPromptId;

        public CommunityPromptService(HttpClient? httpClient = null, string? userDataPath = null,
            Func<IPromptValidator?>? validatorProvider = null)
        {
            _ownsHttpClient = httpClient == null;
            _httpClient = httpClient ?? new HttpClient();
            if (_ownsHttpClient) _httpClient.Timeout = TimeSpan.FromSeconds(30);
            _validatorProvider = validatorProvider ?? (() => new PromptValidator());

            _promptsFolder = Path.Combine(userDataPath ?? CorePaths.UserData, Companion.InstalledCommunityPrompts.FolderName);
            _manifestCachePath = Path.Combine(_promptsFolder, "manifest-cache.json");

            // Create prompts folder if needed
            if (!Directory.Exists(_promptsFolder))
            {
                Directory.CreateDirectory(_promptsFolder);
            }

            // Load cached manifest
            LoadCachedManifest();

            Log.Debug("CommunityPromptService initialized. Prompts folder: {Folder}", _promptsFolder);
        }

        #region Manifest & Discovery

        /// <summary>
        /// Fetches available community prompts from the server.
        /// </summary>
        public async Task<List<CommunityPromptManifestEntry>> GetAvailablePromptsAsync(bool forceRefresh = false)
        {
            // Skip network request if offline mode is enabled
            if (CoreSettings.Current?.OfflineMode == true)
            {
                Log.Debug("Offline mode enabled, using cached prompts only");
                return _availablePrompts;
            }

            if (!forceRefresh && _availablePrompts.Count > 0)
            {
                return _availablePrompts;
            }

            try
            {
                var response = await _httpClient.GetAsync(PromptsManifestUrl);
                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync();
                    var manifest = JsonConvert.DeserializeObject<CommunityPromptsManifest>(json);

                    if (manifest?.Prompts != null)
                    {
                        _availablePrompts = new List<CommunityPromptManifestEntry>(manifest.Prompts);

                        // Cache the manifest
                        await File.WriteAllTextAsync(_manifestCachePath, json);

                        Log.Information("Fetched {Count} community prompts from server", _availablePrompts.Count);
                    }
                }
                else
                {
                    Log.Warning("Failed to fetch community prompts manifest: {Status}", response.StatusCode);
                }
            }
            catch (Exception ex)
            {
                Log.Warning("Error fetching community prompts manifest: {Error}", ex.Message);
                Error?.Invoke(this, ex);
            }

            return _availablePrompts;
        }

        private void LoadCachedManifest()
        {
            try
            {
                if (File.Exists(_manifestCachePath))
                {
                    var json = File.ReadAllText(_manifestCachePath);
                    var manifest = JsonConvert.DeserializeObject<CommunityPromptsManifest>(json);
                    if (manifest?.Prompts != null)
                    {
                        _availablePrompts = new List<CommunityPromptManifestEntry>(manifest.Prompts);
                        Log.Debug("Loaded {Count} prompts from manifest cache", _availablePrompts.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Could not load manifest cache: {Error}", ex.Message);
            }
        }

        #endregion

        #region Install & Remove

        /// <summary>
        /// Downloads and installs a community prompt by ID.
        /// </summary>
        public async Task<CommunityPrompt?> InstallPromptAsync(string promptId)
        {
            // Block downloads in offline mode
            if (CoreSettings.Current?.OfflineMode == true)
            {
                Log.Information("Offline mode enabled, prompt download blocked");
                return null;
            }

            try
            {
                var url = $"{PromptsDownloadUrl}/{promptId}";
                var response = await _httpClient.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to download prompt {Id}: {Status}", promptId, response.StatusCode);
                    return null;
                }

                var json = await response.Content.ReadAsStringAsync();
                var prompt = JsonConvert.DeserializeObject<CommunityPrompt>(json);

                if (prompt == null)
                {
                    Log.Warning("Failed to parse prompt {Id}", promptId);
                    return null;
                }

                // Save to local storage
                var filePath = GetPromptFilePath(promptId);
                await File.WriteAllTextAsync(filePath, json);

                // Add to installed list
                var settings = CoreSettings.Current;
                if (settings != null && !settings.InstalledCommunityPromptIds.Contains(promptId))
                {
                    settings.InstalledCommunityPromptIds.Add(promptId);
                    CoreSettings.Save();
                }

                prompt.IsInstalled = true;
                PromptInstalled?.Invoke(this, prompt);

                Log.Information("Installed community prompt: {Name} by {Author}", prompt.Name, prompt.Author);
                return prompt;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error installing prompt {Id}", promptId);
                Error?.Invoke(this, ex);
                return null;
            }
        }

        /// <summary>
        /// Removes an installed prompt.
        /// </summary>
        public void RemovePrompt(string promptId)
        {
            try
            {
                // Remove file
                var filePath = GetPromptFilePath(promptId);
                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                }

                // Remove from installed list
                var settings = CoreSettings.Current;
                if (settings != null)
                {
                    settings.InstalledCommunityPromptIds.Remove(promptId);

                    // Deactivate if this was the active prompt
                    if (settings.ActiveCommunityPromptId == promptId)
                    {
                        settings.ActiveCommunityPromptId = null;
                    }

                    CoreSettings.Save();
                }

                PromptRemoved?.Invoke(this, promptId);
                Log.Information("Removed community prompt: {Id}", promptId);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error removing prompt {Id}", promptId);
                Error?.Invoke(this, ex);
            }
        }

        /// <summary>
        /// Gets an installed prompt by ID.
        /// </summary>
        public CommunityPrompt? GetInstalledPrompt(string promptId)
        {
            return Companion.InstalledCommunityPrompts.Load(_promptsFolder, promptId, ActivePromptId);
        }

        /// <summary>
        /// Gets all installed prompts.
        /// </summary>
        public List<CommunityPrompt> GetInstalledPrompts()
        {
            var prompts = new List<CommunityPrompt>();

            foreach (var id in InstalledPromptIds)
            {
                var prompt = GetInstalledPrompt(id);
                if (prompt != null)
                {
                    prompts.Add(prompt);
                }
            }

            return prompts;
        }

        #endregion

        #region Activate & Deactivate

        /// <summary>
        /// Activates a community prompt, applying its settings.
        /// </summary>
        public bool ActivatePrompt(string promptId)
        {
            var prompt = GetInstalledPrompt(promptId);
            if (prompt == null)
            {
                Log.Warning("Cannot activate prompt {Id} - not installed", promptId);
                return false;
            }

            var settings = CoreSettings.Current;
            if (settings == null) return false;

            // CCBill AI Addendum: gate community/asset prompts that ship a SlutModePersonality
            // when SlutMode is currently on. Caller is responsible for the modal acknowledgement;
            // the service refuses activation if the gate has not been cleared.
            var slutModeOn = settings.SlutModeEnabled;
            var probe = new Models.PersonalityPreset { PromptSettings = prompt.PromptSettings };
            if (ExplicitContentGate.RequiresAcknowledgement(probe, slutModeOn)
                && !ExplicitContentGate.IsAlreadyAcknowledged(settings.CompanionPrompt))
            {
                Log.Warning("ActivatePrompt {Id} refused: explicit-content acknowledgement not granted", promptId);
                return false;
            }

            // P2-H10: run PromptValidator against the user-content fields BEFORE
            // applying them to CompanionPrompt. Soft validator (consistent with the
            // editor surface) - we log every flagged field to moderation.log and
            // surface a non-blocking advisory toast, but the activation proceeds.
            // ModerationGuard at inference time remains the load-bearing layer.
            try
            {
                var validator = _validatorProvider();
                if (validator != null && prompt.PromptSettings != null)
                {
                    var ps = prompt.PromptSettings;
                    var fieldsToScan = new (string Name, string Text)[]
                    {
                        ("Personality", ps.Personality ?? string.Empty),
                        ("SlutModePersonality", ps.SlutModePersonality ?? string.Empty),
                        ("KnowledgeBase", ps.KnowledgeBase ?? string.Empty),
                        ("ExplicitReaction", ps.ExplicitReaction ?? string.Empty),
                        ("ContextReactions", ps.ContextReactions ?? string.Empty),
                    };

                    var flaggedFields = new List<string>();
                    foreach (var (name, text) in fieldsToScan)
                    {
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        var result = validator.Validate(text);
                        if (!result.Clean)
                        {
                            flaggedFields.Add(name);
                            CoreModerationLog.RecordEdit(name, result.MatchedPatterns.Count, surface: "community_prompt");
                        }
                    }

                    if (flaggedFields.Count > 0)
                    {
                        Log.Information(
                            "CommunityPromptService.ActivatePrompt {Id}: PromptValidator flagged {Count} field(s): {Fields}",
                            promptId, flaggedFields.Count, string.Join(",", flaggedFields));

                        ValidationAdvisory?.Invoke(this, flaggedFields.Count);
                    }
                }
            }
            catch (Exception ex)
            {
                // Validator failures must not block activation - soft surface.
                Log.Debug("CommunityPromptService PromptValidator pass failed: {Error}", ex.Message);
            }

            // Apply the prompt's persona text, and nothing else (owner, 7.4.8). A prompt file serialises a
            // whole CompanionPromptSettings, and adopting that object reset the player's AI provider, endpoint
            // and key, AI permission switches, haptic cap, shortcuts and explicit acknowledgement to whatever
            // the file held. Those stay the player's own; only the six text fields the catalogue sends move.
            if (prompt.PromptSettings == null)
            {
                Log.Warning("Cannot activate prompt {Id} - it carries no prompt settings", promptId);
                return false;
            }
            var live = settings.CompanionPrompt ??= CompanionPromptSettings.GetDefaults();
            ApplyPersonaText(prompt.PromptSettings, live);
            live.UseCustomPrompt = true;
            settings.ActiveCommunityPromptId = promptId;
            CoreSettings.Save();

            prompt.IsActive = true;
            PromptActivated?.Invoke(this, prompt);

            Log.Information("Activated community prompt: {Name}", prompt.Name);
            return true;
        }

        /// <summary>
        /// Takes the custom/community prompt off the wire so the active preset owns it again.
        /// Clears BOTH halves of the override: <c>UseCustomPrompt</c> is what the prompt mux reads
        /// (<see cref="BambiSprite.UsesCustomPrompt"/>), and <c>ActiveCommunityPromptId</c> is what
        /// the Companion tab's readout reads — leaving either behind is a UI that disagrees with the
        /// wire. Static so the preset path can call it before <c>App.CommunityPrompts</c> exists;
        /// a null service must never leave a stale override standing. Returns true if anything moved.
        /// The prompt TEXT is deliberately kept, so re-ticking "use custom prompt" restores the edits.
        /// </summary>
        public static bool ClearCustomPromptOverride(AppSettings? settings) =>
            PersonalityService.ClearCustomPromptOverride(settings);

        /// <summary>
        /// Deactivates the current community prompt, reverting to defaults.
        /// </summary>
        public void DeactivatePrompt()
        {
            var settings = CoreSettings.Current;
            if (settings == null) return;

            ClearCustomPromptOverride(settings);
            CoreSettings.Save();

            Log.Information("Deactivated community prompt, using default/custom settings");
        }

        #endregion

        #region Export & Import

        /// <summary>
        /// Exports the current companion settings as a shareable community prompt.
        /// </summary>
        public CommunityPrompt ExportCurrentSettings(string name, string author, string description)
        {
            var prompt = CommunityPrompt.FromCurrentSettings(name, author, description);
            return prompt;
        }

        /// <summary>
        /// Saves an exported prompt to a file for sharing.
        /// </summary>
        public async Task<string> SavePromptToFileAsync(CommunityPrompt prompt, string filePath)
        {
            var json = JsonConvert.SerializeObject(prompt, Formatting.Indented);
            await File.WriteAllTextAsync(filePath, json);
            Log.Information("Exported prompt to: {Path}", filePath);
            return filePath;
        }

        /// <summary>
        /// Imports a prompt from a JSON file.
        /// Uses the file name (minus .json) as the prompt name.
        /// </summary>
        public CommunityPrompt? ImportFromFile(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                {
                    Log.Warning("Import file not found: {Path}", filePath);
                    return null;
                }

                var json = File.ReadAllText(filePath);
                var prompt = JsonConvert.DeserializeObject<CommunityPrompt>(json);

                if (prompt == null)
                {
                    Log.Warning("Failed to parse prompt file: {Path}", filePath);
                    return null;
                }

                // Generate new ID to avoid conflicts
                prompt.Id = Guid.NewGuid().ToString("N");

                // Use file name as prompt name (minus .json extension)
                prompt.Name = Path.GetFileNameWithoutExtension(filePath);

                // Save to local prompts folder
                var localPath = GetPromptFilePath(prompt.Id);
                File.WriteAllText(localPath, JsonConvert.SerializeObject(prompt, Formatting.Indented));

                // Add to installed list
                var settings = CoreSettings.Current;
                if (settings != null && !settings.InstalledCommunityPromptIds.Contains(prompt.Id))
                {
                    settings.InstalledCommunityPromptIds.Add(prompt.Id);
                    CoreSettings.Save();
                }

                prompt.IsInstalled = true;
                PromptInstalled?.Invoke(this, prompt);

                Log.Information("Imported prompt: {Name} by {Author}", prompt.Name, prompt.Author);
                return prompt;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error importing prompt from {Path}", filePath);
                Error?.Invoke(this, ex);
                return null;
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// Copies the six persona text fields of a prompt (the same six the server catalogue sends) onto the
        /// player's live settings. Every other field of <paramref name="from"/> is ignored on purpose.
        /// </summary>
        internal static void ApplyPersonaText(CompanionPromptSettings from, CompanionPromptSettings to)
        {
            to.Personality = from.Personality ?? string.Empty;
            to.ExplicitReaction = from.ExplicitReaction ?? string.Empty;
            to.SlutModePersonality = from.SlutModePersonality ?? string.Empty;
            to.KnowledgeBase = from.KnowledgeBase ?? string.Empty;
            to.ContextReactions = from.ContextReactions ?? string.Empty;
            to.OutputRules = from.OutputRules ?? string.Empty;
        }

        private string GetPromptFilePath(string promptId)
        {
            // Manifest IDs and imported GUIDs are filenames, never paths outside the prompt store.
            if (string.IsNullOrWhiteSpace(promptId) || promptId.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0)
                throw new ArgumentException("Invalid community prompt ID", nameof(promptId));
            return Path.Combine(_promptsFolder, $"{promptId}.json");
        }

        #endregion

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ownsHttpClient) _httpClient.Dispose();
        }
    }
}
