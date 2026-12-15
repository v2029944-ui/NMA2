use crate::paths::clean;
use crate::report::{Issue, Kind, Report};
use semver::Version;
use serde::Serialize;
use serde_json::Value;
use std::collections::BTreeMap;

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Mod {
    pub id: String,
    pub name: String,
    pub version: String,
    #[serde(skip)]
    required: Vec<(String, String)>,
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

fn version(raw: &str) -> Option<Version> {
    let text = raw.trim_start_matches(['v', 'V']);
    Version::parse(text)
        .ok()
        .or_else(|| Version::parse(&format!("{text}.0")).ok())
        .or_else(|| Version::parse(&format!("{text}.0.0")).ok())
}

pub fn check(report: &mut Report) {
    let mut index = BTreeMap::<String, Vec<(usize, &Mod)>>::new();
    for (i, package) in report.packages.iter().enumerate() {
        for info in &package.mods {
            index
                .entry(info.id.to_lowercase())
                .or_default()
                .push((i, info));
        }
    }
    // Group a shared requirement by ID and minimum version. Never combine different
    // minimum versions or silently accept a dependency we could not compare.
    let mut requirements = BTreeMap::<(String, &str, &str), Issue>::new();
    let mut issues = Vec::new();
    for group in index.values() {
        if group.len() > 1 {
            let mut sources: Vec<usize> = group.iter().map(|(i, _)| *i).collect();
            sources.dedup();
            issues.push(Issue {
                kind: Kind::Conflict,
                code: "sameId",
                path: group[0].1.id.clone(),
                sources,
                detail: String::new(),
            });
        }
        for &(i, info) in group {
            for (name, minimum) in &info.required {
                let id = name.to_lowercase();
                let found = index.get(&id);
                let code = match found {
                    None => "missing",
                    Some(_) if minimum.is_empty() => continue,
                    Some(available) => {
                        let min = version(minimum);
                        let mut unknown = false;
                        let satisfied = available.iter().any(|(_, other)| {
                            if let (Some(min), Some(v)) = (&min, version(&other.version)) {
                                v.cmp_precedence(min).is_ge()
                            } else {
                                unknown = true;
                                false
                            }
                        });
                        if satisfied {
                            continue;
                        }
                        if unknown {
                            "unknownVersion"
                        } else {
                            "outdated"
                        }
                    }
                };
                let entry = requirements.entry((id, minimum, code)).or_insert_with(|| {
                    let mut sources = found
                        .into_iter()
                        .flatten()
                        .map(|(p, _)| *p)
                        .collect::<Vec<_>>();
                    sources.dedup();
                    Issue {
                        kind: Kind::Dependency,
                        code,
                        path: name.clone(),
                        sources,
                        detail: minimum.clone(),
                    }
                });
                if !entry.sources.contains(&i) {
                    entry.sources.push(i);
                }
            }
        }
    }
    for mut issue in requirements.into_values() {
        issue.sources.sort_unstable();
        issues.push(issue);
    }
    for issue in issues {
        report.add(issue);
    }
}
