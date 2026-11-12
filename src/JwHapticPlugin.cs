namespace Loupedeck.JwHapticPlugin
{
    using System;

    // This class contains the plugin-level logic of the Loupedeck plugin.

    public class JwHapticPlugin : Plugin
    {
        // Gets a value indicating whether this is an API-only plugin.
        public override Boolean UsesApplicationApiOnly => true;

        // Gets a value indicating whether this is a Universal plugin or an Application plugin.
        public override Boolean HasNoApplication => true;

        private HapticHttpServer _httpServer;

        // Initializes a new instance of the plugin class.
        public JwHapticPlugin()
        {
            // Initialize the plugin log.
            PluginLog.Init(this.Log);

            // Initialize the plugin resources.
            PluginResources.Init(this.Assembly);
        }

        // This method is called when the plugin is loaded.
        public override void Load()
        {
            // Register one event per supported waveform. The event names come from the same list
            // that generates package/events/DefaultEventSource.yaml and
            // package/events/extra/eventMapping.yaml.
            foreach (var waveform in HapticWaveforms.All)
            {
                this.PluginEvents.AddEvent(waveform.Name, waveform.DisplayName, waveform.Description);
            }

            PluginLog.Info($"Registered {HapticWaveforms.All.Length} haptic waveform events.");

            this._httpServer = new HapticHttpServer(this.RaiseWaveform);
            this._httpServer.Start();
        }

        // This method is called when the plugin is unloaded.
        public override void Unload()
        {
            this._httpServer?.Stop();
            this._httpServer = null;
        }

        // Plays the given waveform by raising the event of the same name.
        public void RaiseWaveform(String waveformName)
        {
            if (!HapticWaveforms.IsKnown(waveformName))
            {
                PluginLog.Warning($"Ignoring unknown haptic waveform '{waveformName}'.");
                return;
            }

            PluginLog.Info($"Raising haptic waveform '{waveformName}'.");
            this.PluginEvents.RaiseEvent(waveformName);
        }
    }
}
