namespace NeoHub.Services.Models
{
    /// <summary>
    /// State of a single partition (no longer contains zones).
    /// </summary>
    public class PartitionState
    {
        public byte PartitionNumber { get; set; }
        public string? Name { get; set; }
        public string DisplayName => Name ?? $"Partition {PartitionNumber}";
        public bool IsReady { get; set; }
        public PartitionStatus Status { get; set; } = PartitionStatus.Unknown;
        public DateTime LastUpdated { get; set; } = DateTime.UtcNow;

        // Exit delay tracking
        public bool ExitDelayActive { get; set; }
        public DateTime? ExitDelayStartedAt { get; set; }
        public int ExitDelayDurationSeconds { get; set; }
        public bool ExitDelayAudible { get; set; }
        public bool ExitDelayUrgent { get; set; }

        /// <summary>
        /// Whether the partition is in entry delay. Kept separate from <see cref="Status"/> so the
        /// armed mode is not lost. This does not expire with the countdown: it stays set until the
        /// panel reports what happened next (disarm, ready status, or delay stopped).
        /// </summary>
        public bool EntryDelayActive { get; set; }

        // Entry delay countdown, for display only. Not known when the delay was found by a status read.
        public DateTime? EntryDelayStartedAt { get; set; }
        public int EntryDelayDurationSeconds { get; set; }
        public bool EntryDelayUrgent { get; set; }

        public void ClearEntryDelay()
        {
            EntryDelayActive = false;
            EntryDelayStartedAt = null;
            EntryDelayDurationSeconds = 0;
            EntryDelayUrgent = false;
        }

        /// <summary>
        /// Whether the partition is in any armed state (including arming during exit delay).
        /// Entry delay only runs on an armed partition, so it counts as armed even if the
        /// armed mode is not known.
        /// </summary>
        public bool IsArmed => Status is PartitionStatus.ArmedAway
                                      or PartitionStatus.ArmedHome
                                      or PartitionStatus.ArmedNight
                                      or PartitionStatus.Arming
                                || EntryDelayActive;

        /// <summary>
        /// The effective status, accounting for exit and entry delay.
        /// During exit delay, this returns Arming regardless of the stored Status.
        /// During entry delay, this returns Pending unless the partition is in alarm.
        /// </summary>
        public PartitionStatus EffectiveStatus =>
            ExitDelayActive && ExitDelayRemaining.HasValue && ExitDelayRemaining.Value > TimeSpan.Zero
                ? PartitionStatus.Arming
                : EntryDelayActive && Status != PartitionStatus.Triggered
                    ? PartitionStatus.Pending
                    : Status;

        /// <summary>
        /// Returns the remaining exit delay time, or null if no delay is active.
        /// </summary>
        public TimeSpan? ExitDelayRemaining =>
            Remaining(ExitDelayActive, ExitDelayStartedAt, ExitDelayDurationSeconds);

        /// <summary>
        /// Returns the remaining entry delay time, or null if no delay is active or its length is not known.
        /// </summary>
        public TimeSpan? EntryDelayRemaining =>
            Remaining(EntryDelayActive, EntryDelayStartedAt, EntryDelayDurationSeconds);

        private static TimeSpan? Remaining(bool active, DateTime? startedAt, int durationSeconds)
        {
            if (!active || !startedAt.HasValue)
                return null;

            var remaining = TimeSpan.FromSeconds(durationSeconds) - (DateTime.UtcNow - startedAt.Value);
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
    }
}