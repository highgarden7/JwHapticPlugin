use std::{collections::BTreeMap, fmt};

use serde::{Deserialize, Serialize};
use serde_json::Value;

/// Rust app schema, intentionally separate from the legacy C# v6 schema.
pub const CONFIG_VERSION: u32 = 1;
pub const DEFAULT_PLUGIN_URL: &str = "http://127.0.0.1:47800/";

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct Config {
    pub version: u32,
    pub enabled: bool,
    pub plugin_base_url: String,
    /// Preserve extension fields while later steps add typed profiles/mappings.
    #[serde(flatten)]
    pub extensions: BTreeMap<String, Value>,
}

impl Default for Config {
    fn default() -> Self {
        Self {
            version: CONFIG_VERSION,
            enabled: true,
            plugin_base_url: DEFAULT_PLUGIN_URL.into(),
            extensions: BTreeMap::new(),
        }
    }
}

#[derive(Debug)]
pub struct ConfigError(pub String);

impl fmt::Display for ConfigError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(&self.0)
    }
}

impl std::error::Error for ConfigError {}

impl Config {
    /// URL syntax is validated by the HTTP adapter, keeping core independent.
    pub fn validate(&self) -> Result<(), ConfigError> {
        if self.version != CONFIG_VERSION {
            return Err(ConfigError(format!(
                "Unsupported config version: {}",
                self.version
            )));
        }
        if self.plugin_base_url.trim().is_empty() {
            return Err(ConfigError("pluginBaseUrl must not be empty".into()));
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn defaults_and_extension_fields_round_trip() {
        let mut config: Config = serde_json::from_str("{}").unwrap();
        assert_eq!(config, Config::default());
        config
            .extensions
            .insert("futureProfiles".into(), serde_json::json!([]));
        let json = serde_json::to_string(&config).unwrap();
        assert!(json.contains("pluginBaseUrl"));
        assert_eq!(serde_json::from_str::<Config>(&json).unwrap(), config);
        assert!(config.validate().is_ok());
    }

    #[test]
    fn unsupported_schema_and_empty_url_are_rejected() {
        let mut config = Config {
            version: 6,
            ..Config::default()
        };
        assert!(config.validate().is_err());
        config.version = CONFIG_VERSION;
        config.plugin_base_url = "  ".into();
        assert!(config.validate().is_err());
    }
}
