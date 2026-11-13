use std::{fs, io::Write, path::PathBuf};

use directories::ProjectDirs;
use jwhaptic_core::config::Config;

pub type StoreResult<T> = Result<T, Box<dyn std::error::Error + Send + Sync>>;

#[derive(Clone)]
pub struct ConfigStore {
    pub directory: PathBuf,
}

#[cfg(test)]
mod tests {
    use super::*;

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
                let config: Config = serde_json::from_slice(&bytes)?;
                config.validate()?;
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
