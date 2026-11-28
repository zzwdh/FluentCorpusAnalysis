use std::{env, fs, path::Path, process::Command};

const FILES: [&str; 2] = ["jieba-v1.bin", "wordnet-v1.bin"];
const SEED: u64 = 14695981039346656037;

// The source fingerprint is an incremental-build check, not a security mechanism.
fn append(signature: u64, bytes: &[u8]) -> u64 {
    bytes.iter().fold(signature, |sig, &b| (sig ^ u64::from(b)).wrapping_mul(1099511628211))
}

fn watch(path: &Path) {
    println!("cargo:rerun-if-changed={}", path.display());
}

fn main() {
    let root = Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap();
    let packed = root.join("native/models");
    let out = env::var_os("OUT_DIR").expect("Cargo build output");
    let out = Path::new(&out);
    let list = packed.join("inputs.txt");
    watch(&list);
    let mut signature = SEED;
    for name in fs::read_to_string(list).unwrap().lines().filter(|line| !line.is_empty()) {
        let input = root.join(name);
        watch(&input);
        signature = append(append(signature, name.as_bytes()), &[0]);
        let bytes = fs::read(input).unwrap_or_else(|e| panic!("missing lexical model input {name}: {e}"));
        signature = if name.ends_with(".gz") {
            append(signature, &bytes)
        } else {
            append(signature, std::str::from_utf8(&bytes).unwrap().replace("\r\n", "\n").as_bytes())
        };
    }
    let manifest = packed.join("manifest.txt");
    watch(&manifest);
    for file in FILES {
        watch(&packed.join(file));
    }
    let manifest = fs::read_to_string(manifest).unwrap_or_default();
    let hashes: Vec<_> = manifest.split_whitespace().collect();
    let bundled = hashes.len() == 4 && hashes[0] == "FCA1"
        && u64::from_str_radix(hashes[1], 16) == Ok(signature)
        && FILES.iter().zip(&hashes[2..]).all(|(file, hash)| {
            fs::read(packed.join(file)).is_ok_and(|bytes| u64::from_str_radix(hash, 16) == Ok(append(SEED, &bytes)))
        });
    if bundled {
        for file in FILES {
            fs::copy(packed.join(file), out.join(file)).expect("copy checked lexical model");
        }
        return;
    }

    // Refresh from the original resources when the generator or dictionary inputs change.
    // Ordinary clean/offline builds use the checked snapshots and require only Cargo.
    let dotnet = env::var_os("DOTNET_HOST_PATH").unwrap_or_else(|| "dotnet".into());
    watch(&root.join("global.json"));
    println!("cargo:rerun-if-env-changed=DOTNET_HOST_PATH");
    let status = Command::new(dotnet)
        .current_dir(root)
        .args(["run", "--project", "tools/LexicalModelCompiler", "-c", "Release", "--no-launch-profile",
               "--disable-build-servers", "-p:UseSharedCompilation=false", "--artifacts-path"])
        .arg(out.join("generator"))
        .arg("--")
        .arg(root.join("src/WordZ.Core/Analysis/Data"))
        .arg(out)
        .status()
        .expect("start the .NET lexical model compiler; restore its project if the dictionaries were updated");
    assert!(status.success(), "lexical model compiler failed: {status}");
}
