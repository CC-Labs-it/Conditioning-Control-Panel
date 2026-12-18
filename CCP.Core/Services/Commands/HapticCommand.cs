using System;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.CommandData;
using Serilog;

namespace ConditioningControlPanel.Services.Commands
{
    public class HapticCommand : ICommand
    {
        public const int MaxDurationSec = 10;

        private readonly HapticCommandData _data;
        private readonly CancellationToken _token;
        public HapticCommand(HapticCommandData data, CancellationToken token = default) { _data = data; _token = token; }

        internal static double ClampIntensity(double requested)
        {
            var limit = CoreSettings.Current?.CompanionPrompt?.MaxAiHapticIntensity ?? 0.6;
            return double.IsFinite(requested) && double.IsFinite(limit) ? Math.Clamp(requested, 0, Math.Clamp(limit, 0, 1)) : 0;
        }

        public async Task<bool> ExecuteAsync()
        {
            var duration = Math.Clamp(_data.Duration, 0, MaxDurationSec);
            var intensity = ClampIntensity(_data.Intensity);

            try
            {
                var service = CoreHaptics.Service;
                if (service == null || _token.IsCancellationRequested) return false;
                await service.PlayCompanionAsync(intensity, duration * 1000, _token);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "HapticCommand failed");
                return false;
            }
        }
    }
}
