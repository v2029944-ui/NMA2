use crate::manifest::Mod;
use crate::report::{Issue, Kind, Package};
use nma2_match::meets_version;
use std::collections::BTreeMap;

pub fn check(packages: &[Package]) -> Vec<Issue> {
    let mut index = BTreeMap::<String, Vec<(usize, &Mod)>>::new();
    for (i, package) in packages.iter().enumerate() {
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
                        let mut unknown = false;
                        let satisfied = available.iter().any(|(_, other)| {
                            if let Some(meets) = meets_version(&other.version, minimum) {
                                meets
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
    issues
}
