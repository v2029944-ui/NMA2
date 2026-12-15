use crate::manifest::Mod;
use serde::Serialize;

#[derive(Serialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct Package {
    pub files: usize,
    pub bytes: u64,
    pub fingerprint: String,
    pub mods: Vec<Mod>,
}

#[derive(Serialize, Clone, Copy, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub enum Kind {
    Error,
    Conflict,
    Dependency,
    Duplicate,
}

#[derive(Serialize)]
pub struct Issue {
    pub kind: Kind,
    pub code: &'static str,
    pub path: String,
    pub sources: Vec<usize>,
    pub detail: String,
}

impl Issue {
    pub fn error(code: &'static str, source: usize, path: &str) -> Self {
        Self {
            kind: Kind::Error,
            code,
            path: crate::paths::clean(path),
            sources: vec![source],
            detail: String::new(),
        }
    }
}

#[derive(Serialize, Default)]
pub struct Totals {
    pub errors: usize,
    pub conflicts: usize,
    pub dependencies: usize,
    pub duplicates: usize,
}

#[derive(Serialize)]
pub struct Report {
    pub version: u8,
    pub packages: Vec<Package>,
    pub totals: Totals,
    pub findings: Vec<Issue>,
}

impl Report {
    pub fn new(size: usize) -> Self {
        Self {
            version: crate::PROTOCOL,
            packages: (0..size).map(|_| Package::default()).collect(),
            totals: Totals::default(),
            findings: Vec::new(),
        }
    }

    pub fn add(&mut self, issue: Issue) {
        let counter = match issue.kind {
            Kind::Error => &mut self.totals.errors,
            Kind::Conflict => &mut self.totals.conflicts,
            Kind::Dependency => &mut self.totals.dependencies,
            Kind::Duplicate => &mut self.totals.duplicates,
        };
        *counter += 1;
        // Retain examples per category, never let a large number of duplicates
        // obscure errors or missing dependencies. Counters remain exact.
        if *counter <= 1000 {
            self.findings.push(issue);
        }
    }
}
