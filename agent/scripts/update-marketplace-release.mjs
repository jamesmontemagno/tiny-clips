import { readFile, writeFile } from "node:fs/promises";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

const versionPattern = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
const repo = "jamesmontemagno/tiny-clips";

export function isPinnedMarketplaceRelease(entry) {
    const source = entry?.source;
    return typeof entry?.version === "string" && versionPattern.test(entry.version) &&
        source?.source === "github" && source.repo === repo && source.path === "." &&
        (source.ref === "main" || source.ref === `agent-v${entry.version}`) &&
        /^[0-9a-f]{40}$/i.test(source.sha ?? "");
}

function compareVersions(left, right) {
    const a = left.match(versionPattern);
    const b = right.match(versionPattern);
    if (!a || !b) throw new Error("Marketplace releases must use stable semantic versions.");
    for (let index = 1; index <= 3; index += 1) {
        const difference = BigInt(a[index]) - BigInt(b[index]);
        if (difference) return difference < 0n ? -1 : 1;
    }
    return 0;
}

export async function updateMarketplaceRelease(root, version, tag, sha) {
    if (!versionPattern.test(version) || tag !== `agent-v${version}` || !/^[0-9a-f]{40}$/i.test(sha)) {
        throw new Error("Expected a stable Agent version, its matching tag, and a full 40-character commit SHA.");
    }

    const marketplacePath = resolve(root, ".github/plugin/marketplace.json");
    const marketplace = JSON.parse(await readFile(marketplacePath, "utf8"));
    const entries = Array.isArray(marketplace.plugins)
        ? marketplace.plugins.filter((entry) => entry?.name === "tinyclips") : [];
    if (entries.length !== 1 || typeof entries[0].version !== "string") {
        throw new Error("Marketplace must contain exactly one versioned tinyclips plugin entry.");
    }

    const entry = entries[0];
    if (!isPinnedMarketplaceRelease(entry)) {
        throw new Error("Marketplace plugin must point to a pinned GitHub source before a release update.");
    }
    const versionComparison = compareVersions(entry.version, version);
    if (versionComparison > 0 || (versionComparison === 0 && entry.source.ref === "main")) return false;

    const source = { source: "github", repo, path: ".", ref: tag, sha: sha.toLowerCase() };
    if (entry.version !== version || JSON.stringify(entry.source) !== JSON.stringify(source)) {
        entry.version = version;
        entry.source = source;
        await writeFile(marketplacePath, JSON.stringify(marketplace, null, 2) + "\n");
    }
    return true;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
    const [version, tag, sha] = process.argv.slice(2);
    if (!version || !tag || !sha || process.argv.length !== 5) {
        throw new Error("Usage: node agent/scripts/update-marketplace-release.mjs <version> <tag> <sha>");
    }
    const updated = await updateMarketplaceRelease(process.cwd(), version, tag, sha);
    if (!updated) process.stdout.write(`Marketplace was not changed for ${tag}; it is already pinned to this or a newer release.\n`);
}
