using System.ComponentModel.DataAnnotations;
using DSC.TLink.ITv2;

namespace NeoHub.Services.Settings
{
    /// <summary>
    /// Application-level settings for user preferences and panel control options.
    /// Binds to the "Application" section in appsettings.json / userSettings.json
    /// </summary>
    [Display(Name = "Application Settings", Description = "User preferences and panel control options")]
    public class ApplicationSettings
    {
        public const string SectionName = "Application";

        /// <summary>
        /// TCP port for panel connections (default: 3072)
        /// </summary>
        [Display(
            Name = "Server Port",
            Description = "TCP port for panel connections",
            GroupName = "Network",
            Order = 10)]
        [Range(1, 65535)]
        public int ListenPort { get; set; } = ConnectionSettings.DefaultListenPort;

        /// <summary>
        /// Arm Home (Stay) and Night from Home Assistant / Homebridge with no entry delay, as the
        /// keypad's [*][9] does: Delay zones then alarm at once. Away keeps its entry delay.
        /// </summary>
        [Display(
            Name = "Home and Night without entry delay",
            Description = "Arm Home and Night from Home Assistant or Homebridge with no entry delay, so Delay zones alarm at once. Away keeps its entry delay.",
            GroupName = "Arming",
            Order = 20)]
        public bool HomeAndNightNoEntryDelay { get; set; }
    }
}
