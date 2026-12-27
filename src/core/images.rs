//! Content-addressed image files in <data>/images (name = hash + extension).
//! SVG is not accepted: it could run scripts when served from this origin.

use crate::log_info;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

pub const MAX_BYTES: usize = 8 * 1024 * 1024;
/// An image that nothing uses is deleted after a week: until then an undo or a restored copy finds it.
const KEEP_UNUSED_SECS: i64 = 7 * 24 * 3600;
/// Since when each unused image is unused (image id -> Unix time), next to the images.
const UNUSED_FILE: &str = "unused.json";

pub struct ImageStore {
    dir: PathBuf,
}

pub fn content_type(id: &str) -> Option<&'static str> {
    match id.rsplit('.').next()? {
        "png" => Some("image/png"),
        "jpg" => Some("image/jpeg"),
        "gif" => Some("image/gif"),
        "webp" => Some("image/webp"),
        _ => None,
    }
}

fn detect_extension(b: &[u8]) -> Option<&'static str> {
    if b.len() >= 8 && b[..4] == [0x89, 0x50, 0x4E, 0x47] {
        return Some("png");
    }
    if b.len() >= 3 && b[..3] == [0xFF, 0xD8, 0xFF] {
        return Some("jpg");
    }
    if b.len() >= 6 && &b[..4] == b"GIF8" {
        return Some("gif");
    }
    if b.len() >= 12 && &b[..4] == b"RIFF" && &b[8..12] == b"WEBP" {
        return Some("webp");
    }
    None
}

fn valid_id(id: &str) -> bool {
    let Some((hash, ext)) = id.split_once('.') else { return false };
    hash.len() == 32 && hash.bytes().all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c)) && matches!(ext, "png" | "jpg" | "gif" | "webp")
}

impl ImageStore {
    pub fn new(dir: PathBuf) -> Self {
        Self { dir }
    }

    /// Saves the image (deduplicated) and returns its id, or None if the format is not supported.
    pub fn save(&self, data: &[u8]) -> Option<String> {
        let ext = detect_extension(data)?;
        let id = format!("{}.{}", &hex::encode(Sha256::digest(data))[..32], ext);
        let path = self.dir.join(&id);
        if !path.exists() {
            let tmp = self.dir.join(format!("{id}.tmp"));
            std::fs::write(&tmp, data).ok()?;
            std::fs::rename(&tmp, &path).ok()?;
            log_info!("Image saved: {id} ({} KB)", data.len() / 1024);
        }
        Some(id)
    }

    pub fn path_for(&self, id: &str) -> Option<PathBuf> {
        if !valid_id(id) {
            return None;
        }
        let p = self.dir.join(id);
        p.exists().then_some(p)
    }

    /// Deletes the images that `texts` (everything that can refer to one) have not named for a week.
    /// Returns how many.
    pub fn clean(&self, texts: &[String], now: i64) -> std::io::Result<usize> {
        let list = self.dir.join(UNUSED_FILE);
        let before: BTreeMap<String, i64> = std::fs::read_to_string(&list).ok().and_then(|s| serde_json::from_str(&s).ok()).unwrap_or_default();
        let mut unused = BTreeMap::new();
        let mut deleted = 0;
        for e in std::fs::read_dir(&self.dir)?.flatten() {
            let id = e.file_name().to_string_lossy().to_string();
            if !valid_id(&id) || texts.iter().any(|t| t.contains(&id)) {
                continue;
            }
            let since = before.get(&id).copied().unwrap_or(now);
            if now - since >= KEEP_UNUSED_SECS && std::fs::remove_file(e.path()).is_ok() {
                deleted += 1;
            } else {
                unused.insert(id, since);
            }
        }
        if unused != before {
            std::fs::write(&list, serde_json::to_string(&unused).unwrap_or_default())?;
        }
        Ok(deleted)
    }
}

/// The files that can refer to an image: the configuration with its previous and damaged versions
/// (config.json*) and the copies made before the changes of an AI. Err if one cannot be read.
pub fn referring_files(root: &Path, backups: &Path) -> std::io::Result<Vec<String>> {
    let mut texts = Vec::new();
    for (dir, prefix) in [(root, "config.json"), (backups, "")] {
        let entries = match std::fs::read_dir(dir) {
            Ok(e) => e,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => continue,
            Err(e) => return Err(e),
        };
        for e in entries {
            let e = e?;
            if e.file_type()?.is_file() && e.file_name().to_string_lossy().starts_with(prefix) {
                texts.push(String::from_utf8_lossy(&std::fs::read(e.path())?).into_owned());
            }
        }
    }
    Ok(texts)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::paths::AppPaths;

    #[test]
    fn deletes_only_what_nothing_uses_for_a_week() {
        let paths = AppPaths::test("images");
        let backups = paths.root.join("backups");
        std::fs::create_dir_all(&backups).unwrap();
        let store = ImageStore::new(paths.images_dir());
        let image = |n: u8| store.save(&[0xFF, 0xD8, 0xFF, n]).unwrap();
        let (used, broken, undo, unused) = (image(1), image(2), image(3), image(4));
        std::fs::write(paths.config_file(), format!(r#"{{"imageId":"{used}"}}"#)).unwrap();
        std::fs::write(paths.root.join("config.json.broken-1"), &broken).unwrap();
        std::fs::write(backups.join("1.json"), &undo).unwrap();
        std::fs::write(paths.images_dir().join("note.txt"), "").unwrap();
        let texts = || referring_files(&paths.root, &backups).unwrap();

        let day = 24 * 3600;
        assert_eq!(store.clean(&texts(), 0).unwrap(), 0);
        assert_eq!(store.clean(&texts(), 6 * day).unwrap(), 0);
        // Used again for a while: the week starts over.
        assert_eq!(store.clean(&[unused.clone(), broken.clone(), undo.clone(), used.clone()], 6 * day).unwrap(), 0);
        assert_eq!(store.clean(&texts(), 8 * day).unwrap(), 0);
        assert_eq!(store.clean(&texts(), 15 * day).unwrap(), 1);
        assert!(store.path_for(&unused).is_none());
        assert!([&used, &broken, &undo].iter().all(|id| store.path_for(id).is_some()));
        assert!(paths.images_dir().join("note.txt").exists());
        let _ = std::fs::remove_dir_all(&paths.root);
    }
}
