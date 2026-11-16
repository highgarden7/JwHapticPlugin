use base64::Engine;
use jwhaptic_core::agents::{AgentMappings, supported};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    fs,
    io::Write,
    path::{Path, PathBuf},
};
pub type Result<T> = std::result::Result<T, Box<dyn std::error::Error + Send + Sync>>;
const MARKER: &str = "JwHapticMapper:agent-hooks:v1";
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Plan {
    pub source: String,
    pub path: PathBuf,
    pub before: Option<String>,
    pub after: String,
    pub forward_path: PathBuf,
    pub forward_before: Option<String>,
    pub forward_after: String,
    pub install: bool,
}
pub struct Installer {
    home: PathBuf,
    directory: PathBuf,
}
impl Installer {
    pub fn new(home: PathBuf, directory: PathBuf) -> Self {
        Self { home, directory }
    }
    pub fn path(&self, source: &str) -> Result<PathBuf> {
        Ok(self.home.join(match source {
            "claude" => ".claude/settings.json",
            "codex" => ".codex/hooks.json",
            _ => return Err("Unknown source".into()),
        }))
    }
    fn forward_path(&self) -> PathBuf {
        self.directory.join(if cfg!(windows) {
            "JwHapticMapper-forward.ps1"
        } else {
            "JwHapticMapper-forward.sh"
        })
    }
    pub fn installed(&self, source: &str) -> bool {
        self.path(source)
            .ok()
            .and_then(|p| fs::read_to_string(p).ok())
            .and_then(|s| serde_json::from_str::<Value>(&s).ok())
            .and_then(|v| {
                v.get("hooks").and_then(Value::as_object).map(|events| {
                    events.values().any(|groups| {
                        groups.as_array().is_some_and(|groups| {
                            groups
                                .iter()
                                .any(|g| g["hooks"].as_array().is_some_and(|a| a.iter().any(owned)))
                        })
                    })
                })
            })
            .unwrap_or(false)
    }
    pub fn plan(&self, source: &str, install: bool, mappings: &AgentMappings) -> Result<Plan> {
        let path = self.path(source)?;
        let before = read_optional(&path)?;
        let forward_path = self.forward_path();
        let forward_before = read_optional(&forward_path)?;
        let mut root: Value = if let Some(s) = &before {
            serde_json::from_str(s)?
        } else {
            json!({})
        };
        let object = root
            .as_object_mut()
            .ok_or("Hook settings must be a JSON object")?;
        if !object.contains_key("hooks") {
            object.insert("hooks".into(), json!({}));
        }
        let hooks = object
            .get_mut("hooks")
            .and_then(Value::as_object_mut)
            .ok_or("hooks must be an object")?;
        for groups in hooks.values_mut() {
            let groups = groups
                .as_array_mut()
                .ok_or("hook event groups must be arrays")?;
            for group in groups.iter_mut() {
                if let Some(handlers) = group.get_mut("hooks") {
                    let handlers = handlers
                        .as_array_mut()
                        .ok_or("hook handlers must be arrays")?;
                    handlers.retain(|h| !owned(h));
                }
            }
            groups.retain(|g| {
                !(g["hooks"].as_array().is_some_and(|a| a.is_empty())
                    && g.as_object().is_some_and(|o| {
                        o.keys().all(|k| matches!(k.as_str(), "matcher" | "hooks"))
                    }))
            });
        }
        if install {
            let mut events: Vec<(String, Option<String>)> = if source == "claude" {
                vec![
                    ("Stop".into(), None),
                    ("Notification".into(), None),
                    ("PreToolUse".into(), Some("AskUserQuestion".into())),
                    ("SubagentStop".into(), None),
                ]
            } else {
                vec![
                    ("Stop".into(), None),
                    ("PermissionRequest".into(), None),
                    (
                        "PreToolUse".into(),
                        Some("(^|__)(request_user_input|request_user_input_async)$".into()),
                    ),
                ]
            };
            events.extend([
                ("PostToolUse".into(), None),
                ("UserPromptSubmit".into(), None),
            ]);
            for (key, entry) in mappings.source(source) {
                if key.starts_with("raw.")
                    && supported(source, key)
                    && entry.mode != "off"
                    && ((entry.mode == "custom" && entry.action.is_some())
                        || !entry.conditions.is_empty())
                {
                    events.push((key[4..].into(), None));
                }
            }
            for (event, matcher) in events {
                let command = self.command(source)?;
                let mut handler = json!({"type":"command","command":command,"timeout":3});
                if cfg!(windows) {
                    if source == "codex" {
                        handler["commandWindows"] = handler["command"].clone();
                    } else {
                        handler["shell"] = json!("powershell");
                    }
                }
                let mut group = json!({"hooks":[handler]});
                if let Some(m) = matcher {
                    group["matcher"] = json!(m);
                }
                hooks
                    .entry(event)
                    .or_insert_with(|| json!([]))
                    .as_array_mut()
                    .ok_or("hook event must be an array")?
                    .push(group);
            }
        }
        Ok(Plan {
            source: source.into(),
            path,
            before,
            after: serde_json::to_string_pretty(&root)?,
            forward_path,
            forward_before,
            forward_after: forward_script().into(),
            install,
        })
    }
    fn command(&self, source: &str) -> Result<String> {
        self.path(source)?;
        let path = self.forward_path();
        let path = path.to_str().ok_or("Non-Unicode forwarding path")?;
        if cfg!(windows) {
            let code = format!(
                "try {{ & '{}' -Source '{}' }} catch {{}} ; exit 0",
                path.replace('\'', "''"),
                source
            );
            let bytes: Vec<u8> = code.encode_utf16().flat_map(u16::to_le_bytes).collect();
            let code = base64::engine::general_purpose::STANDARD.encode(bytes);
            Ok(format!(
                "cmd.exe /d /s /c \"powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {code} >nul 2>&1 & rem {MARKER}\""
            ))
        } else {
            Ok(format!(
                "/bin/sh '{}' '{}' >/dev/null 2>&1 # {MARKER}",
                path.replace('\'', "'\\''"),
                source
            ))
        }
    }
    pub fn apply(&self, plan: &Plan) -> Result<()> {
        if plan.path != self.path(&plan.source)?
            || plan.forward_path != self.forward_path()
            || plan.forward_after != forward_script()
        {
            return Err("Invalid hook preview".into());
        }
        if read_optional(&plan.path)? != plan.before
            || read_optional(&plan.forward_path)? != plan.forward_before
        {
            return Err("미리보기 후 파일이 변경됐습니다. 다시 미리보기를 여세요.".into());
        }
        // Rebuild the expected merge from the proposed event set, then ownership
        // check all added commands. Never accept arbitrary commands from UI input.
        let after: Value = serde_json::from_str(&plan.after)?;
        for groups in after["hooks"]
            .as_object()
            .ok_or("Invalid hook JSON")?
            .values()
        {
            for g in groups.as_array().ok_or("Invalid groups")? {
                if let Some(handlers) = g["hooks"].as_array() {
                    for handler in handlers.iter().filter(|h| owned(h)) {
                        let expected = self.command(&plan.source)?;
                        if handler["command"].as_str() != Some(&expected)
                            || handler
                                .get("commandWindows")
                                .is_some_and(|w| w.as_str() != Some(&expected))
                        {
                            return Err("Unexpected hook command".into());
                        }
                    }
                }
            }
        }
        if plan.install {
            atomic_backup_write(&plan.forward_path, &plan.forward_after)?;
        }
        atomic_backup_write(&plan.path, &plan.after)
    }
}
fn owned(handler: &Value) -> bool {
    handler["type"] == "command"
        && ["command", "commandWindows"].iter().any(|key| {
            handler[*key].as_str().is_some_and(|s| {
                s.contains(&format!("& rem {MARKER}")) || s.contains(&format!("# {MARKER}"))
            })
        })
}
fn read_optional(path: &Path) -> Result<Option<String>> {
    match fs::read_to_string(path) {
        Ok(s) => Ok(Some(s)),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e.into()),
    }
}
pub fn atomic_backup_write(path: &Path, text: &str) -> Result<()> {
    let parent = path.parent().ok_or("No parent directory")?;
    fs::create_dir_all(parent)?;
    if let Some(old) = read_optional(path)? {
        if old == text {
            return Ok(());
        }
        let unique = tempfile::NamedTempFile::new_in(parent)?;
        let suffix = unique
            .path()
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("backup");
        let backup = path.with_file_name(format!(
            "{}.bak-{}-{suffix}",
            path.file_name().unwrap_or_default().to_string_lossy(),
            chrono::Local::now().format("%Y%m%d-%H%M%S-%3f")
        ));
        fs::copy(path, backup)?;
    }
    let mut temp = tempfile::NamedTempFile::new_in(parent)?;
    temp.write_all(text.as_bytes())?;
    temp.as_file().sync_all()?;
    temp.persist(path)?;
    Ok(())
}
pub fn forward_script() -> &'static str {
    if cfg!(windows) {
        include_str!("forward.ps1")
    } else {
        include_str!("forward.sh")
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn install_remove_preserves_foreign_settings_backs_up_and_rejects_stale_preview() {
        let root = tempfile::tempdir().unwrap();
        let installer = Installer::new(root.path().into(), root.path().join("scripts"));
        for source in ["claude", "codex"] {
            let path = installer.path(source).unwrap();
            fs::create_dir_all(path.parent().unwrap()).unwrap();
            let original = r#"{"keep":42,"hooks":{"Stop":[{"hooks":[{"type":"command","command":"echo JwHapticMapper unrelated"}]}]}}"#;
            fs::write(&path, original).unwrap();
            let plan = installer
                .plan(source, true, &AgentMappings::default())
                .unwrap();
            assert_eq!(fs::read_to_string(&path).unwrap(), original);
            installer.apply(&plan).unwrap();
            assert!(installer.installed(source));
            assert_eq!(
                serde_json::from_str::<Value>(&fs::read_to_string(&path).unwrap()).unwrap()["keep"],
                42
            );
            let remove = installer
                .plan(source, false, &AgentMappings::default())
                .unwrap();
            installer.apply(&remove).unwrap();
            assert!(!installer.installed(source));
            assert!(fs::read_to_string(&path).unwrap().contains("unrelated"));
            let stale = installer
                .plan(source, true, &AgentMappings::default())
                .unwrap();
            fs::write(&path, "{}").unwrap();
            assert!(installer.apply(&stale).is_err());
        }
    }
}
