#![forbid(unsafe_code)]

mod archive;
mod dependencies;
mod manifest;
mod paths;
mod release;
mod report;

use archive::scan;
use report::{Issue, Report};
use serde::Deserialize;
use std::io::{self, Read, Write};
use std::path::PathBuf;

const PROTOCOL: u8 = 1;
const MAX_INPUT: u64 = 1024 * 1024;
const MAX_PACKAGES: usize = 128;

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Request {
    version: u8,
    paths: Vec<PathBuf>,
}

fn analyze(request: &Request, mut progress: impl FnMut(usize)) -> Report {
    let mut report = Report::new(request.paths.len());
    let mut budget = archive::Budget::default();
    let mut files = archive::FileIndex::new();
    for (i, path) in request.paths.iter().enumerate() {
        progress(i);
        match scan(path, i, &mut files, &mut budget, &mut report) {
            Ok(package) => report.packages[i] = package,
            Err(code) => report.add(Issue::error(code, i, "")),
        }
    }
    progress(request.paths.len());
    for issue in dependencies::check(&report.packages) {
        report.add(issue);
    }
    archive::compare(files, &mut report);
    report
}

fn read_request<T: serde::de::DeserializeOwned>(input: impl Read) -> Result<T, &'static str> {
    let mut bytes = Vec::new();
    input
        .take(MAX_INPUT + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| "input")?;
    if bytes.len() > MAX_INPUT as usize {
        return Err("inputLimit");
    }
    serde_json::from_slice(&bytes).map_err(|_| "json")
}

fn run(input: impl Read, mut output: impl Write) -> Result<(), &'static str> {
    let request: Request = read_request(input)?;
    if request.version != PROTOCOL || !(1..=MAX_PACKAGES).contains(&request.paths.len()) {
        return Err("request");
    }
    // Keep stdout as a single JSON document. Only a numeric queue index is
    // exposed on the progress channel, never a path or manifest value.
    let result = analyze(&request, |i| eprintln!("progress {i}"));
    serde_json::to_writer(&mut output, &result).map_err(|_| "output")?;
    output.flush().map_err(|_| "output")
}

fn main() {
    // No paths, manifests or other user data in diagnostics.
    let input = io::stdin().lock();
    let result = match std::env::args_os().nth(1) {
        Some(arg) if arg == "--verify-release" => release::verify(input),
        Some(arg) if arg == "--inspect-package" || arg == "--read-cover" => {
            // A decoder panic must never print an untrusted name or payload.
            std::panic::set_hook(Box::new(|_| eprintln!("nma2-engine: decoder")));
            if std::env::args_os().nth(2).is_some() {
                Err("command")
            } else {
                archive::package::run(input, io::stdout().lock(), arg == "--read-cover")
            }
        }
        Some(_) => Err("command"),
        None => run(input, io::BufWriter::new(io::stdout().lock())),
    };
    if let Err(code) = result {
        eprintln!("nma2-engine: {code}");
        std::process::exit(if code == "changed" { 3 } else { 2 });
    }
}

#[cfg(test)]
mod tests;
