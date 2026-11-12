namespace Loupedeck.JwHapticPlugin
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    // THE single source of truth for the supported waveforms.
    //
    // The identifiers and descriptions below are taken verbatim from the "Waveform Groups"
    // section of https://logitech.github.io/actions-sdk-docs/csharp/haptics/haptics-getting-started
    //
    // package/events/DefaultEventSource.yaml and package/events/extra/eventMapping.yaml are
    // generated from this list: every waveform gets one event of the same name that maps back
    // onto itself. When editing this array, update both YAML files to match.
    internal static class HapticWaveforms
    {
        public static readonly HapticWaveform[] All =
        {
            // State change waveforms.
            new HapticWaveform("sharp_state_change", "Sharp State Change", "Short, high-intensity pulse for discrete state transitions (button presses, toggles)"),
            new HapticWaveform("damp_state_change", "Damp State Change", "Gradual intensity change for smooth state transitions"),

            // Collision waveforms.
            new HapticWaveform("sharp_collision", "Sharp Collision", "High-intensity impact simulation for collision events"),
            new HapticWaveform("damp_collision", "Damp Collision", "Medium-intensity impact with gradual decay"),
            new HapticWaveform("subtle_collision", "Subtle Collision", "Low-intensity feedback for light contact events"),

            // Alert waveforms.
            new HapticWaveform("happy_alert", "Happy Alert", "Positive feedback pattern for success states"),
            new HapticWaveform("angry_alert", "Angry Alert", "Attention-grabbing pattern for error conditions"),
            new HapticWaveform("completed", "Completed", "Confirmation pattern for task completion"),

            // Special waveforms.
            new HapticWaveform("square", "Square", "Sharp-edged waveform with defined start/stop points"),
            new HapticWaveform("wave", "Wave", "Smooth sinusoidal pattern with gradual transitions"),
            new HapticWaveform("firework", "Firework", "Multi-burst pattern with varying intensities"),
            new HapticWaveform("mad", "Mad", "High-frequency chaotic pattern"),
            new HapticWaveform("knock", "Knock", "Repetitive impact pattern"),
            new HapticWaveform("jingle", "Jingle", "Musical-style pattern with multiple tones"),
            new HapticWaveform("ringing", "Ringing", "Continuous oscillating pattern"),
        };

        // Waveform identifiers in the order they are declared above.
        public static readonly String[] Names = HapticWaveforms.All.Select(waveform => waveform.Name).ToArray();

        // Event names are case-sensitive, so the lookup is an exact ordinal match.
        private static readonly HashSet<String> KnownNames = new HashSet<String>(HapticWaveforms.Names, StringComparer.Ordinal);

        // The waveform used by the Press Counter test command.
        public const String TestWaveform = "sharp_state_change";

        public static Boolean IsKnown(String name) => name != null && HapticWaveforms.KnownNames.Contains(name);
    }
}
