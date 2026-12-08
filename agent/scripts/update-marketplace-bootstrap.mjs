import { execFile } from "node:child_process";
import { readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { promisify } from "node:util";
import { pathToFileURL } from "node:url";

const execFileAsync = promisify(execFile);
const VERSION_PATTERN = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;

async function git(root, args) {
    const { stdout } = await execFileAsync("git", args, {
        cwd: root,
        encoding: "utf8",
        windowsHide: true,
    });
    return stdout.trim();
}

async function isAncestor(root, commit, head) {
    try {
        await git(root, ["merge-base", "--is-ancestor", commit, head]);
        return true;
    } catch (error) {
        if (error.code === 1 || error.code === 128) {
            return false;
        }
        throw error;
    }
}

export async function updateMarketplaceBootstrap(root) {
    const marketplacePath = join(root, ".github", "plugin", "marketplace.json");
    const marketplaceText = await readFile(marketplacePath, "utf8");
    const marketplace = JSON.parse(marketplaceText);
    const entries = Array.isArray(marketplace.plugins)
        ? marketplace.plugins.filter((entry) => entry?.name === "tinyclips") : [];
    if (entries.length !== 1) {
        throw new Error("Marketplace must contain exactly one Tiny Clips plugin entry.");
    }

    const entry = entries[0];
    const source = entry.source;
    if (source?.source !== "github" || source.repo !== "jamesmontemagno/tiny-clips" ||
        source.path !== "." || source.ref !== "main" ||
        !/^[0-9a-f]{40}$/.test(source.sha ?? "")) {
        return false;
    }

    const [project, pluginText, registryText, mcpText] = await Promise.all([
        readFile(join(root, "agent", "src", "TinyClips.Cli", "TinyClips.Cli.csproj"), "utf8"),
        readFile(join(root, "plugin.json"), "utf8"),
        readFile(join(root, "agent", "src", "TinyClips.Cli", ".mcp", "server.json"), "utf8"),
        readFile(join(root, "mcp.json"), "utf8"),
    ]);
    const version = project.match(/<PackageVersion>([^<]+)<\/PackageVersion>/)?.[1];
    if (entry.version !== version) {
        return false;
    }
    if (!version || !VERSION_PATTERN.test(version)) {
        throw new Error("Agent CLI package version must be a stable semantic version.");
    }

    const plugin = JSON.parse(pluginText);
    const registry = JSON.parse(registryText);
    const server = JSON.parse(mcpText).mcpServers?.tinyclips;
    if (plugin.version !== version || registry.version !== version ||
        registry.packages?.length !== 1 || registry.packages[0]?.identifier !== "TinyClips" ||
        registry.packages[0]?.version !== version || server?.command !== "dotnet" ||
        JSON.stringify(server.args) !== JSON.stringify([
            "dnx", `TinyClips@${version}`, "--verbosity", "quiet", "--yes", "--", "mcp",
        ])) {
        throw new Error("The marketplace bootstrap must match the stable CLI, plugin, registry, and MCP launch versions.");
    }

    const releaseTag = `agent-v${version}`;
    try {
        await git(root, ["rev-parse", "--verify", `refs/tags/${releaseTag}^{commit}`]);
    } catch (error) {
        if (error.code === 1 || error.code === 128) {
            return false;
        }
        throw error;
    }

    const head = await git(root, ["rev-parse", "HEAD"]);
    if (await isAncestor(root, source.sha, head)) {
        return false;
    }

    source.sha = head;
    await writeFile(marketplacePath, `${JSON.stringify(marketplace, null, 2)}\n`);
    return true;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
    const changed = await updateMarketplaceBootstrap(process.cwd());
    console.log(changed
        ? "Updated the bootstrap marketplace pin to the current main commit."
        : "The marketplace bootstrap pin does not need an update.");
}
