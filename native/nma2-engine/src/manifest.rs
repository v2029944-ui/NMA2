use crate::paths::clean;
use serde::Serialize;
use serde_json::Value;

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Mod {
    pub id: String,
    pub name: String,
    pub version: String,
    #[serde(skip)]
    pub(crate) required: Vec<(String, String)>,
}

fn get<'a>(v: &'a Value, key: &str) -> Option<&'a Value> {
    v.as_object()?
        .iter()
        .find(|(k, _)| k.eq_ignore_ascii_case(key))
        .map(|(_, value)| value)
}

fn field(v: &Value, key: &str) -> String {
    get(v, key)
        .and_then(Value::as_str)
        .map(|s| clean(s.trim()))
        .unwrap_or_default()
}

/// Other mod managers use manifest.json too. Only treat a manifest as SMAPI
/// metadata when it has a UniqueID. No network lookups, no installed-state assumptions.
pub fn parse(data: &[u8]) -> Option<Mod> {
    let json: Value =
        serde_json::from_slice(data.strip_prefix(b"\xef\xbb\xbf").unwrap_or(data)).ok()?;
    let id = field(&json, "UniqueID");
    if id.is_empty() {
        return None;
    }
    let mut required = Vec::new();
    let dependencies = get(&json, "Dependencies")
        .and_then(Value::as_array)
        .into_iter()
        .flatten();
    for dep in dependencies.chain(get(&json, "ContentPackFor")) {
        let dep_id = field(dep, "UniqueID");
        if dep_id.is_empty() || get(dep, "IsRequired").and_then(Value::as_bool) == Some(false) {
            continue;
        }
        required.push((dep_id, field(dep, "MinimumVersion")));
    }
    Some(Mod {
        id,
        version: field(&json, "Version"),
        name: field(&json, "Name"),
        required,
    })
}
