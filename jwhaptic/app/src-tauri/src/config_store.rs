use std::{fs, io::Write, path::PathBuf};

use directories::ProjectDirs;
use jwhaptic_core::config::Config;

pub type StoreResult<T> = Result<T, Box<dyn std::error::Error + Send + Sync>>;

#[derive(Clone)]
pub struct ConfigStore {
    pub directory: PathBuf,
}

impl ConfigStore {
    pub fn discover() -> StoreResult<Self> {
        let dirs = ProjectDirs::from("dev", "jwhaptic", "JwHaptic")
            .ok_or("OS app configuration directory is unavailable")?;
        Ok(Self {
            directory: dirs.config_dir().into(),
        })
    }

    pub fn load(&self) -> StoreResult<Config> {
        let path = self.directory.join("config.json");
        match fs::read(&path) {
            Ok(bytes) => {
                let original = String::from_utf8(bytes)?;
                let value: serde_json::Value = serde_json::from_str(&original)?;
                // The user explicitly requested copying the existing C# setup.
                // Only the minimal Rust bootstrap config is auto-replaced.
                if value.get("version").and_then(serde_json::Value::as_u64) == Some(1)
                    && value.get("profiles").is_none()
                    && Self::discover().is_ok_and(|canonical| canonical.directory == self.directory)
                    && Self::legacy_path().is_some_and(|p| p.is_file())
                {
                    return self.import_legacy();
                }
                let config = Config::from_json(&original)?;
                if value.get("version").and_then(serde_json::Value::as_u64)
                    != Some(config.version as u64)
                {
                    self.backup("config", &original)?;
                    self.save(&config)?;
                }
                Ok(config)
            }
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
                let config = Config::default();
                self.save(&config)?;
                Ok(config)
            }
            Err(error) => Err(error.into()),
        }
    }

    pub fn legacy_path() -> Option<PathBuf> {
        directories::BaseDirs::new()
            .map(|dirs| dirs.config_dir().join("JwHapticMapper/config.json"))
    }
    fn backup(&self, label: &str, original: &str) -> StoreResult<PathBuf> {
        fs::create_dir_all(&self.directory)?;
        let mut file = tempfile::Builder::new()
            .prefix(&format!(
                "{label}-{}-",
                chrono::Local::now().format("%Y%m%d-%H%M%S-%3f")
            ))
            .suffix(".bak.json")
            .tempfile_in(&self.directory)?;
        file.write_all(original.as_bytes())?;
        file.as_file().sync_all()?;
        let (_, path) = file.keep()?;
        Ok(path)
    }
    pub fn import_legacy(&self) -> StoreResult<Config> {
        let source = Self::legacy_path().ok_or("C# 설정 폴더를 찾지 못했습니다")?;
        self.import_from_path(&source)
    }
    fn import_from_path(&self, source: &std::path::Path) -> StoreResult<Config> {
        let original = fs::read_to_string(source)?;
        let mut config = Config::from_json(&original)?;
        config.extensions.insert(
            "legacyImported".into(),
            serde_json::json!({"path":source,"at":chrono::Utc::now().to_rfc3339()}),
        );
        // Backups live only in the Rust directory. Never write the C# original.
        self.backup("imported-csharp", &original)?;
        if let Ok(current) = fs::read_to_string(self.directory.join("config.json")) {
            self.backup("config-before-import", &current)?;
        }
        self.save(&config)?;
        tracing::info!(source=%source.display(),"Copied C# settings into Rust configuration");
        Ok(config)
    }

    pub fn save(&self, config: &Config) -> StoreResult<()> {
        config.validate()?;
        fs::create_dir_all(&self.directory)?;
        // Same-directory replacement: no delete-before-rename gap on Windows.
        let mut temp = tempfile::NamedTempFile::new_in(&self.directory)?;
        temp.write_all(&serde_json::to_vec_pretty(config)?)?;
        temp.write_all(b"\n")?;
        temp.as_file().sync_all()?;
        temp.persist(self.directory.join("config.json"))?;
        #[cfg(unix)]
        fs::File::open(&self.directory)?.sync_all()?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    include!("config_store_parity.rs");

    #[test]
    fn legacy_copy_preserves_original_and_backs_up_both_configs() {
        let directory = tempfile::tempdir().unwrap();
        let source = directory.path().join("csharp.json");
        let original = include_str!("../../../../src/JwHapticMapper/config.v6.example.json");
        fs::write(&source, original).unwrap();
        let store = ConfigStore {
            directory: directory.path().join("rust"),
        };
        store.load().unwrap();
        let imported = store.import_from_path(&source).unwrap();
        assert_eq!(fs::read_to_string(&source).unwrap(), original);
        assert_eq!(imported.version, 6);
        assert!(imported.extensions.contains_key("legacyImported"));
        assert_eq!(store.load().unwrap(), imported);
        assert_eq!(fs::read_dir(&store.directory).unwrap().count(), 3);
    }

    #[test]
    fn bootstrap_migration_keeps_exact_original_backup() {
        let directory = tempfile::tempdir().unwrap();
        let store = ConfigStore {
            directory: directory.path().into(),
        };
        let original = r#"{"version":1,"enabled":false,"pluginBaseUrl":"http://127.0.0.1:47800"}"#;
        fs::write(directory.path().join("config.json"), original).unwrap();
        let migrated = store.load().unwrap();
        assert_eq!(migrated.version, 6);
        assert!(!migrated.enabled);
        assert!(!migrated.profiles[0].rules.is_empty());
        let backup = fs::read_dir(directory.path())
            .unwrap()
            .map(|entry| entry.unwrap().path())
            .find(|p| p.to_string_lossy().ends_with(".bak.json"))
            .unwrap();
        assert_eq!(fs::read_to_string(backup).unwrap(), original);
    }

    #[test]
    fn atomic_replacement_and_invalid_save_preserve_the_last_valid_file() {
        let directory = tempfile::tempdir().unwrap();
        let store = ConfigStore {
            directory: directory.path().to_path_buf(),
        };
        let mut config = store.load().unwrap();
        assert!(config.enabled);
        config.enabled = false;
        config
            .extensions
            .insert("future".into(), serde_json::json!({"rules": []}));
        store.save(&config).unwrap();
        assert_eq!(store.load().unwrap(), config);
        config.version = 99;
        assert!(store.save(&config).is_err());
        assert!(!store.load().unwrap().enabled);
        assert_eq!(std::fs::read_dir(&store.directory).unwrap().count(), 1);
    }
}
