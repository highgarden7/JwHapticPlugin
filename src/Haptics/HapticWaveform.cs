namespace Loupedeck.JwHapticPlugin
{
    using System;

    // A single haptic waveform supported by the device.
    internal sealed class HapticWaveform
    {
        public HapticWaveform(String name, String displayName, String description)
        {
            this.Name = name;
            this.DisplayName = displayName;
            this.Description = description;
        }

        // Waveform identifier. Doubles as the plugin event name and as the URL segment of
        // POST /haptic/{name}.
        public String Name { get; }

        public String DisplayName { get; }

        public String Description { get; }
    }
}
