import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import test from "node:test";
import { fileURLToPath, pathToFileURL } from "node:url";
import { Script, runInNewContext } from "node:vm";
import { generateReleaseNotes, nextPatchTag, parseReleaseTagVersion, readAgentVersions } from "../release-data.mjs";
import { renderHtml } from "../renderer.mjs";
import { bumpAgentVersion } from "../../../../agent/scripts/bump-version.mjs";
import { updateMarketplaceRelease } from "../../../../agent/scripts/update-marketplace-release.mjs";
import { updateMarketplaceBootstrap } from "../../../../agent/scripts/update-marketplace-bootstrap.mjs";

test("parses app and agent release tag versions", () => {
    assert.deepEqual(parseReleaseTagVersion("v2.4.1-mac"), [2, 4, 1, 0]);
    assert.deepEqual(parseReleaseTagVersion("v2.4.1.3-windows"), [2, 4, 1, 3]);
    assert.deepEqual(parseReleaseTagVersion("agent-v0.2.0-preview.1"), [0, 2, 0, 0]);
});

test("suggests macOS release revisions without changing the app version", () => {
    assert.equal(nextPatchTag("mac", "v2.1.0.0-mac", "2.1.0"), "v2.1.0.1-mac");
    assert.equal(nextPatchTag("mac", "v2.1.0.5-mac", "2.1.0"), "v2.1.0.6-mac");
    assert.equal(nextPatchTag("mac", "v2.1.0-mac", "2.1.0"), "v2.1.0.1-mac");
    assert.equal(nextPatchTag("mac", "v2.1.0.5-mac", "2.2.0"), "v2.2.0.0-mac");
    assert.equal(nextPatchTag("mac", null, "2.1.0"), "v2.1.0.0-mac");
    assert.equal(nextPatchTag("mac", "v1.5.2-mac", "1.5"), "v1.5.3-mac");
    assert.equal(nextPatchTag("windows", "v2.1.0-windows", null), "v2.1.1-windows");
    assert.equal(nextPatchTag("agent", "agent-v0.2.0"), "agent-v0.2.1");
});

test("generates macOS notes from the requested released section", async () => {
    const result = await generateReleaseNotes("mac", "v2.1.0.0-mac");

    assert.match(result.notes, /Studio annotations can be emoji/);
    assert.doesNotMatch(result.notes, /The Release Hub suggests the next fourth component/);
    assert.ok(result.itemCount > 0);
});

test("generates agent release notes from the Agent CLI changelog", async () => {
    const result = await generateReleaseNotes("agent", "0.1.0");

    assert.equal(result.source, "agent/CHANGELOG.md");
    assert.match(result.notes, /dnx TinyClips@0\.1\.0 status/);
    assert.match(result.notes, /NuGet Trusted Publishing/);
    assert.match(result.notes, /cross-platform \.NET 10 Agent CLI/i);
});

test("renders the Agent tab and guarded publish action", () => {
    const html = renderHtml({ instanceId: "test", token: "test" });

    assert.match(html, /data-platform="agent"/);
    assert.match(html, /publish_agent_release/);
    assert.match(html, /create_agent_release_pr/);
    assert.match(html, /NuGet Trusted Publishing/);
    const script = html.match(/<script>([\s\S]*?)<\/script>/)?.[1];
    assert.ok(script);
    assert.doesNotThrow(() => new Script(script));
});

test("Agent dashboard gates publishing on the selected tag and shows its PR", () => {
    const html = renderHtml({ instanceId: "test", token: "test" });
    const script = html.match(/<script>([\s\S]*?)<\/script>/)[1];
    const beforeListeners = script.slice(0, script.indexOf('    document.querySelectorAll("[role=tab]").forEach((tab) => {'));
    const dashboard = { innerHTML: "", querySelectorAll: () => [] };
    const document = { getElementById: (id) => id === "dashboard" ? dashboard : null };
    const context = { document, window: { location: { search: "?platform=agent" } }, URLSearchParams };
    runInNewContext(`${beforeListeners}
      globalThis.renderAgent = (data, tag) => {
        snapshot = data;
        releaseTags.agent = tag;
        renderAgentDashboard();
        return dashboard.innerHTML;
      };`, context);
    const snapshot = {
        git: { canPrepareRelease: true, atMainTip: true, branch: "main" },
        settings: { demoMode: false },
        platforms: { agent: {
            suggestedTag: "agent-v0.2.1",
            packageVersion: "0.2.0",
            packageVersionsConsistent: true,
            marketplacePinned: true,
            packageVersions: { cli: "0.2.0" },
            agentReleasePullRequests: { available: true, pullRequests: [] },
            remoteTags: [],
        } },
    };
    const mismatch = context.renderAgent(snapshot, "agent-v0.3.0");
    assert.match(mismatch, /data-action="create_agent_release_pr" type="button">Create PR/);
    assert.match(mismatch, /data-action="publish_agent_release" type="button" disabled/);
    const match = context.renderAgent(snapshot, "agent-v0.2.0");
    assert.match(match, /data-action="publish_agent_release" type="button">Publish tag/);
    snapshot.platforms.agent.agentReleasePullRequests.pullRequests.push({
        headRefName: "release/agent-v0.3.0", number: 42, state: "OPEN", url: "https://example.invalid/pr/42",
    });
    const pending = context.renderAgent(snapshot, "agent-v0.3.0");
    assert.match(pending, /Release PR #42 is open/);
    assert.match(pending, /data-action="create_agent_release_pr" type="button" disabled/);
});

const repoRoot = resolve(dirname(fileURLToPath(import.meta.url)), "../../../..");

function createAgentFixture(t) {
    const root = mkdtempSync(join(tmpdir(), "tinyclips-agent-release-test-"));
    t.after(() => rmSync(root, { recursive: true, force: true }));
    for (const relative of [
        "agent/scripts/bump-version.mjs",
        "agent/scripts/update-marketplace-bootstrap.mjs",
        "agent/scripts/update-marketplace-release.mjs",
        "agent/src/TinyClips.Cli/TinyClips.Cli.csproj",
        "agent/src/TinyClips.Cli/.mcp/server.json",
        "plugin.json",
        "mcp.json",
        ".github/plugin/marketplace.json",
        ".github/extensions/tinyclips-release-hub/release-data.mjs",
        ".github/extensions/tinyclips-release-hub/settings.mjs",
    ]) {
        const target = join(root, relative);
        mkdirSync(dirname(target), { recursive: true });
        copyFileSync(join(repoRoot, relative), target);
    }
    // A fixed changelog keeps fixtures independent of whether the live Unreleased section is empty, as it is on release branches.
    writeFileSync(join(root, "agent/CHANGELOG.md"), [
        "# Agent CLI Changelog",
        "",
        "## Unreleased",
        "",
        "### Added",
        "- Added a dedicated Agent CLI changelog and release-note workflow.",
        "",
        "## 0.1.0 - 2026-11-01",
        "",
        "### Added",
        "- Initial Agent CLI release.",
        "",
    ].join("\n"));
    return root;
}

test("bumps package metadata and the launch pin, leaving the published marketplace unchanged", async (t) => {
    const root = createAgentFixture(t);
    const marketplacePath = join(root, ".github/plugin/marketplace.json");
    const publishedMarketplace = readFileSync(marketplacePath, "utf8");
    await bumpAgentVersion(root, "0.3.0-preview.1");
    const project = readFileSync(join(root, "agent/src/TinyClips.Cli/TinyClips.Cli.csproj"), "utf8");
    const plugin = JSON.parse(readFileSync(join(root, "plugin.json"), "utf8"));
    const registry = JSON.parse(readFileSync(join(root, "agent/src/TinyClips.Cli/.mcp/server.json"), "utf8"));
    assert.match(project, /<PackageVersion>0\.3\.0-preview\.1<\/PackageVersion>/);
    assert.equal(plugin.version, "0.3.0-preview.1");
    assert.equal(registry.version, plugin.version);
    assert.equal(registry.packages[0].version, plugin.version);
    assert.equal(readFileSync(marketplacePath, "utf8"), publishedMarketplace);
    const mcp = JSON.parse(readFileSync(join(root, "mcp.json"), "utf8"));
    assert.deepEqual(mcp.mcpServers.tinyclips.args,
        ["dnx", `TinyClips@${plugin.version}`, "--verbosity", "quiet", "--yes", "--", "mcp"]);
    await bumpAgentVersion(root, "0.5.0");
    assert.equal(JSON.parse(readFileSync(join(root, "mcp.json"), "utf8")).mcpServers.tinyclips.args[1], "TinyClips@0.5.0");
    assert.equal(readFileSync(marketplacePath, "utf8"), publishedMarketplace);
});

test("preserves unrelated marketplace entries and configured MCP feeds", async (t) => {
    const root = createAgentFixture(t);
    const marketplacePath = join(root, ".github/plugin/marketplace.json");
    const marketplace = JSON.parse(readFileSync(marketplacePath, "utf8"));
    marketplace.plugins.unshift({ name: "other", version: "9.0.0", source: "./other" });
    writeFileSync(marketplacePath, JSON.stringify(marketplace, null, 2) + "\n");
    const mcpPath = join(root, "mcp.json");
    const mcp = JSON.parse(readFileSync(mcpPath, "utf8"));
    mcp.mcpServers.tinyclips.args.splice(2, 0, "--source", "https://feed.example.invalid/v3/index.json");
    mcp.mcpServers.other = { command: "other" };
    writeFileSync(mcpPath, JSON.stringify(mcp, null, 2) + "\n");
    await bumpAgentVersion(root, "0.5.0");
    assert.deepEqual(JSON.parse(readFileSync(marketplacePath, "utf8")).plugins[0], marketplace.plugins[0]);
    mcp.mcpServers.tinyclips.args[1] = "TinyClips@0.5.0";
    assert.deepEqual(JSON.parse(readFileSync(mcpPath, "utf8")), mcp);
});

test("Agent readiness rejects an invalid marketplace pin and MCP launch drift", async (t) => {
    const root = createAgentFixture(t);
    await bumpAgentVersion(root, "0.5.0");
    assert.equal((await readAgentVersions(root)).consistent, true);
    const marketplacePath = join(root, ".github/plugin/marketplace.json");
    const marketplace = readFileSync(marketplacePath, "utf8");
    const mismatchedPin = JSON.parse(marketplace);
    mismatchedPin.plugins.find((entry) => entry.name === "tinyclips").source.ref = "agent-v0.1.0";
    writeFileSync(marketplacePath, JSON.stringify(mismatchedPin, null, 2) + "\n");
    assert.equal((await readAgentVersions(root)).consistent, false);
    writeFileSync(marketplacePath, marketplace);
    const mcpPath = join(root, "mcp.json");
    const mcp = readFileSync(mcpPath, "utf8");
    writeFileSync(mcpPath, mcp.replace("TinyClips@0.5.0", "TinyClips"));
    assert.equal((await readAgentVersions(root)).consistent, false);
    writeFileSync(mcpPath, mcp.replace('"quiet"', '"normal"'));
    assert.equal((await readAgentVersions(root)).consistent, false);
});

test("updates the marketplace only to a published stable release pin", async (t) => {
    const root = createAgentFixture(t);
    const path = join(root, ".github/plugin/marketplace.json");
    // Seed a fixed pin so the test does not depend on the live marketplace release.
    const seeded = JSON.parse(readFileSync(path, "utf8"));
    seeded.plugins[0].version = "0.4.1";
    seeded.plugins[0].source = {
        source: "github",
        repo: "jamesmontemagno/tiny-clips",
        path: ".",
        ref: "agent-v0.4.1",
        sha: "d".repeat(40),
    };
    writeFileSync(path, JSON.stringify(seeded, null, 2) + "\n");
    const before = JSON.parse(readFileSync(path, "utf8"));
    assert.equal(await updateMarketplaceRelease(root, "0.4.0", "agent-v0.4.0", "c".repeat(40)), false);
    assert.deepEqual(JSON.parse(readFileSync(path, "utf8")).plugins[0].source, before.plugins[0].source);
    const updated = await updateMarketplaceRelease(root, "0.5.0", "agent-v0.5.0", "a".repeat(40));
    assert.equal(updated, true);
    const marketplace = JSON.parse(readFileSync(path, "utf8"));
    assert.equal(marketplace.metadata.version, before.metadata.version);
    assert.equal(marketplace.plugins[0].version, "0.5.0");
    assert.deepEqual(marketplace.plugins[0].source, {
        source: "github",
        repo: "jamesmontemagno/tiny-clips",
        path: ".",
        ref: "agent-v0.5.0",
        sha: "a".repeat(40),
    });
    assert.equal(await updateMarketplaceRelease(root, "0.5.0", "agent-v0.5.0", "a".repeat(40)), true);
    assert.equal(await updateMarketplaceRelease(root, "0.4.0", "agent-v0.4.0", "c".repeat(40)), false);
    await assert.rejects(updateMarketplaceRelease(root, "0.5.0-preview.1", "agent-v0.5.0-preview.1", "b".repeat(40)),
        /stable Agent version/);
    assert.equal(await updateMarketplaceRelease(root, "0.4.0", "agent-v0.4.0", "c".repeat(40)), false);
    assert.equal(JSON.parse(readFileSync(path, "utf8")).plugins[0].version, "0.5.0");
});

test("refreshes the bootstrap source to a commit reachable from main", async (t) => {
    const root = createAgentFixture(t);
    const git = (...args) => execFileSync("git", args, {
        cwd: root,
        encoding: "utf8",
        env: { ...process.env, GIT_PAGER: "cat" },
    }).trim();
    git("init", "--quiet", "--initial-branch=main");
    git("config", "user.name", "Release Tests");
    git("config", "user.email", "release-tests@example.invalid");
    git("config", "commit.gpgsign", "false");
    git("add", "agent", "plugin.json", "mcp.json", ".github");
    git("commit", "--quiet", "-m", "Published plugin source");
    // Derive the version from the fixture so release branches, where the package is ahead of the marketplace pin, still exercise the bootstrap.
    const version = JSON.parse(readFileSync(join(root, "plugin.json"), "utf8")).version;
    git("tag", `agent-v${version}`);
    const mainSha = git("rev-parse", "HEAD");
    const marketplacePath = join(root, ".github/plugin/marketplace.json");
    const marketplace = JSON.parse(readFileSync(marketplacePath, "utf8"));
    marketplace.plugins[0].version = version;
    marketplace.plugins[0].source.ref = "main";
    marketplace.plugins[0].source.sha = "a".repeat(40);
    writeFileSync(marketplacePath, JSON.stringify(marketplace, null, 2) + "\n");

    assert.equal(await updateMarketplaceBootstrap(root), true);
    assert.equal(JSON.parse(readFileSync(marketplacePath, "utf8")).plugins[0].source.sha, mainSha);
    assert.equal(await updateMarketplaceBootstrap(root), false);
});

test("upgrades a legacy unpinned launch and remains idempotent", async (t) => {
    const root = createAgentFixture(t);
    const mcpPath = join(root, "mcp.json");
    writeFileSync(mcpPath, readFileSync(mcpPath, "utf8").replace(/TinyClips@[^"]+/, "TinyClips"));
    await bumpAgentVersion(root, "0.5.0");
    assert.equal(JSON.parse(readFileSync(mcpPath, "utf8")).mcpServers.tinyclips.args[1], "TinyClips@0.5.0");
    const paths = ["plugin.json", "mcp.json", ".github/plugin/marketplace.json",
        "agent/src/TinyClips.Cli/TinyClips.Cli.csproj", "agent/src/TinyClips.Cli/.mcp/server.json"];
    const before = paths.map((path) => readFileSync(join(root, path), "utf8"));
    await bumpAgentVersion(root, "0.5.0");
    assert.deepEqual(paths.map((path) => readFileSync(join(root, path), "utf8")), before);
});

for (const malformed of ["marketplace", "launch"]) {
    test(`rejects malformed ${malformed} before writing any metadata`, async (t) => {
        const root = createAgentFixture(t);
        if (malformed === "marketplace") {
            writeFileSync(join(root, ".github/plugin/marketplace.json"), '{"plugins":[]}');
        } else {
            writeFileSync(join(root, "mcp.json"), '{"mcpServers":{"tinyclips":{"command":"dotnet","args":["dnx","Other","--","mcp"]}}}');
        }
        const paths = ["plugin.json", "mcp.json", ".github/plugin/marketplace.json",
            "agent/src/TinyClips.Cli/TinyClips.Cli.csproj", "agent/src/TinyClips.Cli/.mcp/server.json"];
        const before = paths.map((path) => readFileSync(join(root, path), "utf8"));
        await assert.rejects(bumpAgentVersion(root, "0.5.0"), /unexpected shape/);
        assert.deepEqual(paths.map((path) => readFileSync(join(root, path), "utf8")), before);
    });
}

test("rejects invalid versions and unexpected metadata without changing files", async (t) => {
    const root = createAgentFixture(t);
    const project = join(root, "agent/src/TinyClips.Cli/TinyClips.Cli.csproj");
    const plugin = join(root, "plugin.json");
    const registry = join(root, "agent/src/TinyClips.Cli/.mcp/server.json");
    const originals = [project, plugin, registry].map((path) => readFileSync(path, "utf8"));
    await assert.rejects(bumpAgentVersion(root, "01.3.0"), /Invalid agent version/);
    assert.deepEqual([project, plugin, registry].map((path) => readFileSync(path, "utf8")), originals);
    writeFileSync(registry, '{"version":"0.2.0","packages":[]}');
    await assert.rejects(bumpAgentVersion(root, "0.3.0"), /unexpected shape/);
    assert.equal(readFileSync(project, "utf8"), originals[0]);
    assert.equal(readFileSync(plugin, "utf8"), originals[1]);
});

test("creates an Agent bump PR on an isolated branch without publishing a tag", { skip: process.platform === "win32" && "The fake gh executable uses a Unix shebang." }, async (t) => {
    const root = createAgentFixture(t);
    // Keep the starting version below the target, including on release branches.
    await bumpAgentVersion(root, "0.4.0");
    const remote = join(root, "remote.git");
    const bin = join(root, "bin");
    const state = join(root, "pr.json");
    mkdirSync(bin);
    const git = (...args) => execFileSync("git", args, { cwd: root, encoding: "utf8", env: { ...process.env, GIT_PAGER: "cat" } }).trim();
    git("init", "--quiet", "--initial-branch=main");
    writeFileSync(join(root, ".git/info/exclude"), "bin/\npr.json\nremote.git/\n");
    git("config", "user.name", "Release Tests");
    git("config", "user.email", "release-tests@example.invalid");
    git("config", "commit.gpgsign", "false");
    git("add", "agent", "plugin.json", "mcp.json", ".github");
    git("commit", "--quiet", "-m", "Initial fixture\n\nCo-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>");
    git("init", "--bare", "--quiet", remote);
    git("remote", "add", "origin", remote);
    git("push", "--quiet", "-u", "origin", "main");
    const head = git("rev-parse", "HEAD");
    const publishedMarketplace = JSON.parse(readFileSync(join(root, ".github/plugin/marketplace.json"), "utf8"));
    const gh = join(bin, "gh");
    writeFileSync(gh, `#!/usr/bin/env node
const fs = require("node:fs");
const args = process.argv.slice(2);
const state = process.env.RELEASE_TEST_PR;
if (args[0] === "pr" && args[1] === "list") {
  process.stdout.write(fs.existsSync(state) ? "[" + fs.readFileSync(state, "utf8") + "]" : "[]");
} else if (args[0] === "pr" && args[1] === "create") {
  fs.writeFileSync(state, JSON.stringify({number: 42, url: "https://example.invalid/pr/42", state: "OPEN", isDraft: false}));
} else { process.exitCode = 1; }
`);
    chmodSync(gh, 0o755);
    const oldPath = process.env.PATH;
    const oldState = process.env.RELEASE_TEST_PR;
    process.env.PATH = `${bin}${process.platform === "win32" ? ";" : ":"}${oldPath}`;
    process.env.RELEASE_TEST_PR = state;
    t.after(() => {
        process.env.PATH = oldPath;
        if (oldState === undefined) delete process.env.RELEASE_TEST_PR;
        else process.env.RELEASE_TEST_PR = oldState;
    });
    const { performReleaseAction } = await import(pathToFileURL(join(root, ".github/extensions/tinyclips-release-hub/release-data.mjs")).href);
    const input = { tag: "agent-v0.5.0", confirmation: "CREATE PR agent-v0.5.0" };
    await assert.rejects(performReleaseAction("create_agent_release_pr", { ...input, confirmation: "wrong" }), /Confirmation/);
    const result = await performReleaseAction("create_agent_release_pr", input);
    assert.equal(result.pullRequest.number, 42);
    assert.equal(git("branch", "--show-current"), "main");
    assert.equal(git("rev-parse", "HEAD"), head);
    assert.equal(git("status", "--porcelain"), "");
    assert.equal(git("--git-dir", remote, "tag", "--list"), "");
    const branch = "refs/heads/release/agent-v0.5.0";
    assert.match(git("--git-dir", remote, "show", `${branch}:agent/src/TinyClips.Cli/TinyClips.Cli.csproj`), /<PackageVersion>0\.5\.0<\/PackageVersion>/);
    const registry = JSON.parse(git("--git-dir", remote, "show", `${branch}:agent/src/TinyClips.Cli/.mcp/server.json`));
    const plugin = JSON.parse(git("--git-dir", remote, "show", `${branch}:plugin.json`));
    assert.equal(plugin.version, "0.5.0");
    assert.equal(registry.version, plugin.version);
    assert.equal(registry.packages[0].version, plugin.version);
    const marketplace = JSON.parse(git("--git-dir", remote, "show", `${branch}:.github/plugin/marketplace.json`));
    assert.deepEqual(marketplace, publishedMarketplace);
    const mcp = JSON.parse(git("--git-dir", remote, "show", `${branch}:mcp.json`));
    assert.equal(mcp.mcpServers.tinyclips.args[1], `TinyClips@${plugin.version}`);
    const changelog = git("--git-dir", remote, "show", `${branch}:agent/CHANGELOG.md`);
    assert.match(changelog, /## Unreleased\s*\n\s*\n## 0\.5\.0 - \d{4}-\d{2}-\d{2}/);
    assert.match(changelog, /## 0\.5\.0 - \d{4}-\d{2}-\d{2}[\s\S]*Added a dedicated Agent CLI changelog/);
    assert.doesNotMatch(changelog.slice(0, changelog.indexOf("## 0.5.0")), /Added a dedicated Agent CLI changelog/);
    assert.equal((await performReleaseAction("create_agent_release_pr", input)).pullRequest.number, 42);
});
const runners = [
    { name: "Bash", command: "bash", extension: "sh" },
    { name: "PowerShell", command: process.platform === "win32" ? "powershell" : "pwsh", extension: "ps1" },
];
let powerShellAvailable = true;
if (process.platform !== "win32") {
    try {
        execFileSync("pwsh", ["-NoProfile", "-Command", "exit 0"], { stdio: "ignore" });
    } catch {
        powerShellAvailable = false;
    }
}

function createReleaseFixture(t, platform, notes, runner) {
    const root = mkdtempSync(join(tmpdir(), "tinyclips-release-test-"));
    t.after(() => rmSync(root, { recursive: true, force: true }));
    const scriptDir = join(root, ".github", "skills", "tag-new-release");
    mkdirSync(scriptDir, { recursive: true });
    const script = join(scriptDir, `tag-new-release.${runner.extension}`);
    copyFileSync(join(repoRoot, ".github", "skills", "tag-new-release", `tag-new-release.${runner.extension}`), script);
    mkdirSync(join(root, "mac", "TinyClips"), { recursive: true });
    writeFileSync(join(root, "mac", "TinyClips", "Info.plist"), '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleShortVersionString</key><string>2.1.0</string></dict></plist>');
    mkdirSync(join(root, "windows"));
    mkdirSync(join(root, "agent"));
    if (platform === "agent") {
        mkdirSync(join(root, "agent/src/TinyClips.Cli/.mcp"), { recursive: true });
        writeFileSync(join(root, "agent/src/TinyClips.Cli/TinyClips.Cli.csproj"),
            '<Project><PropertyGroup><PackageVersion>0.3.0</PackageVersion></PropertyGroup></Project>');
        writeFileSync(join(root, "plugin.json"), '{"name":"tinyclips","version":"0.3.0"}');
        writeFileSync(join(root, "agent/src/TinyClips.Cli/.mcp/server.json"),
            '{"version":"0.3.0","packages":[{"identifier":"TinyClips","version":"0.3.0"}]}');
        mkdirSync(join(root, ".github/plugin"), { recursive: true });
        writeFileSync(join(root, ".github/plugin/marketplace.json"),
            `{"plugins":[{"name":"tinyclips","version":"0.3.0","source":{"source":"github","repo":"jamesmontemagno/tiny-clips","path":".","ref":"agent-v0.3.0","sha":"${"a".repeat(40)}"}}]}`);
        writeFileSync(join(root, "mcp.json"),
            '{"mcpServers":{"tinyclips":{"command":"dotnet","args":["dnx","TinyClips@0.3.0","--verbosity","quiet","--yes","--","mcp"]}}}');
    }
    const heading = platform === "windows" ? "## [Unreleased]" : "## Unreleased";
    const changelog = join(root,
        platform === "mac" ? "CHANGELOG.md"
            : platform === "windows" ? "windows/CHANGELOG.md"
                : "agent/CHANGELOG.md");
    const original = `# Changelog\n\n${heading}\n\n${notes}\n\n## Previous release\n\n### Fixed\n- Previously released fix.\n`;
    writeFileSync(changelog, original);
    const git = (...args) => execFileSync("git", args, { cwd: root, encoding: "utf8", env: { ...process.env, GIT_PAGER: "cat" } }).trim();
    git("init", "--quiet");
    git("config", "user.name", "Release Tests");
    git("config", "user.email", "release-tests@example.invalid");
    git("config", "commit.gpgsign", "false");
    git("config", "tag.gpgsign", "false");
    git("add", ".");
    git("commit", "--quiet", "-m", "Initial fixture\n\nCo-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>");
    const head = git("rev-parse", "HEAD");
    const tag = platform === "mac" ? "v2.1.0.1-mac"
        : platform === "windows" ? "v2.1.1-windows"
            : "agent-v0.3.0";
    const run = (dryRun = false, allowEmpty = false, tagOverride = tag) => execFileSync(runner.command, [
        ...runner.extension === "sh"
            ? [script, "--platform", platform, "--version", tagOverride]
            : ["-NoProfile", "-File", script, "-Platform", platform, "-Version", tagOverride],
        ...(allowEmpty ? [runner.extension === "sh" ? "--allow-empty" : "-AllowEmpty"] : []),
        ...(dryRun ? [runner.extension === "sh" ? "--dry-run" : "-DryRun"] : []),
    ], { cwd: root, encoding: "utf8", stdio: "pipe" });
    return { root, git, run, changelog, original, head, tag };
}

test("Bash Agent release rejects leading zeros before mutating", { skip: process.platform === "win32" }, (t) => {
    const fixture = createReleaseFixture(t, "agent", "### Added\n- Future Agent release.", runners[0]);

    assert.throws(() => fixture.run(false, false, "agent-v01.2.3"), (error) => {
        assert.match(error.stderr.toString(), /Invalid Agent version format/);
        return true;
    });
    assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
    assert.equal(fixture.git("status", "--porcelain"), "");
    assert.equal(fixture.git("tag", "--list"), "");
});

test("Bash Agent release rejects metadata mismatches before mutating", { skip: process.platform === "win32" }, (t) => {
    const fixture = createReleaseFixture(t, "agent", "### Added\n- Future Agent release.", runners[0]);
    const plugin = join(fixture.root, "plugin.json");
    writeFileSync(plugin, '{"name":"tinyclips","version":"0.4.0"}');
    fixture.git("add", "plugin.json");
    fixture.git("commit", "--quiet", "-m", "Mismatch fixture\n\nCo-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>");

    assert.throws(() => fixture.run(), (error) => {
        assert.match(error.stderr.toString(), /must match committed Agent metadata/);
        assert.match(error.stderr.toString(), /bump-version\.mjs/);
        return true;
    });
    assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
    assert.equal(fixture.git("tag", "--list"), "");
});

test("PowerShell Agent release rejects leading zeros before mutating", { skip: !powerShellAvailable }, (t) => {
    const fixture = createReleaseFixture(t, "agent", "### Added\n- Future Agent release.", runners[1]);

    assert.throws(() => fixture.run(false, false, "agent-v01.2.3"), (error) => {
        assert.match(error.stderr.toString(), /Invalid Agent version format/);
        return true;
    });
    assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
    assert.equal(fixture.git("status", "--porcelain"), "");
    assert.equal(fixture.git("tag", "--list"), "");
});

test("PowerShell Agent release rejects metadata mismatches before mutating", { skip: !powerShellAvailable }, (t) => {
    const fixture = createReleaseFixture(t, "agent", "### Added\n- Future Agent release.", runners[1]);
    const plugin = join(fixture.root, "plugin.json");
    writeFileSync(plugin, '{"name":"tinyclips","version":"0.4.0"}');
    fixture.git("add", "plugin.json");
    fixture.git("commit", "--quiet", "-m", "Mismatch fixture\n\nCo-authored-by: copilot-swe-agent[bot] <198982749+Copilot@users.noreply.github.com>");

    assert.throws(() => fixture.run(false, false, "agent-v0.3.0"), (error) => {
        assert.match(error.stderr.toString(), /must match committed Agent metadata/);
        assert.match(error.stderr.toString(), /bump-version\.mjs/);
        return true;
    });
    assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
    assert.equal(fixture.git("tag", "--list"), "");
});

for (const runner of runners) {
    for (const metadata of ["marketplace pin", "launch"]) {
        test(`${runner.name} Agent release rejects ${metadata} drift before mutating`,
            { skip: runner.extension === "sh" ? process.platform === "win32" : !powerShellAvailable }, (t) => {
                const fixture = createReleaseFixture(t, "agent", "### Added\n- Future Agent release.", runner);
                const file = metadata === "marketplace pin" ? ".github/plugin/marketplace.json" : "mcp.json";
                const path = join(fixture.root, file);
                const original = readFileSync(path, "utf8");
                writeFileSync(path, metadata === "marketplace pin"
                    ? original.replace("a".repeat(40), "not-a-commit")
                    : original.replace("0.3.0", "0.1.0"));
                fixture.git("add", file);
                fixture.git("commit", "--quiet", "-m", "Metadata drift fixture");
                const head = fixture.git("rev-parse", "HEAD");
                assert.throws(() => fixture.run(), (error) => {
                    assert.match(error.stderr.toString(), /must match committed Agent metadata/);
                    return true;
                });
                assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
                assert.equal(fixture.git("rev-parse", "HEAD"), head);
                assert.equal(fixture.git("status", "--porcelain"), "");
                assert.equal(fixture.git("tag", "--list"), "");
            });
    }
}

for (const platform of ["mac", "windows", "agent"]) {
    test(`generates maintenance release notes for ${platform} when Unreleased has no bullets`, async (t) => {
        const fixture = createReleaseFixture(t, platform, "### Fixed\n", runners[0]);
        const moduleDir = join(fixture.root, ".github", "extensions", "tinyclips-release-hub");
        mkdirSync(moduleDir, { recursive: true });
        for (const file of ["release-data.mjs", "settings.mjs"]) {
            copyFileSync(join(repoRoot, ".github", "extensions", "tinyclips-release-hub", file), join(moduleDir, file));
        }
        const { generateReleaseNotes: generate } = await import(pathToFileURL(join(moduleDir, "release-data.mjs")).href);

        const result = await generate(platform, fixture.tag);
        assert.match(result.notes, /Maintenance release\./);
        assert.equal(result.itemCount, 0);
    });
}

for (const runner of runners) {
    for (const platform of ["mac", "windows", "agent"]) {
        const skip = runner.extension === "sh" && platform === "mac" && process.platform !== "darwin"
            ? "The macOS Bash script requires PlistBuddy."
            : runner.extension === "ps1" && !powerShellAvailable
                ? "PowerShell is not installed."
                : false;
        for (const notes of ["", "### Fixed\n"]) {
            test(`${runner.name} ${platform} rejects ${notes ? "heading-only" : "empty"} notes without changing Git or the changelog`, { skip }, (t) => {
                const fixture = createReleaseFixture(t, platform, notes, runner);

                assert.throws(() => fixture.run(), (error) => {
                    assert.match(error.stderr.toString(), /contains no release notes/);
                    return true;
                });
                assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
                assert.equal(fixture.git("status", "--porcelain"), "");
                assert.equal(fixture.git("rev-parse", "HEAD"), fixture.head);
                assert.equal(fixture.git("tag", "--list"), "");
            });
        }

        test(`${runner.name} ${platform} prepares a maintenance release without changing the changelog when explicitly allowed`, { skip }, (t) => {
            const fixture = createReleaseFixture(t, platform, "### Fixed\n", runner);

            const preview = fixture.run(true, true);
            assert.match(preview, /Maintenance release\./);
            assert.match(preview, /Changelog: unchanged/);
            assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
            assert.equal(fixture.git("status", "--porcelain"), "");
            assert.equal(fixture.git("rev-parse", "HEAD"), fixture.head);
            assert.equal(fixture.git("tag", "--list"), "");

            fixture.run(false, true);
            assert.equal(fixture.git("rev-list", "--count", `${fixture.head}..HEAD`), "1");
            assert.equal(fixture.git("diff", "--name-only", `${fixture.head}..HEAD`), "");
            assert.equal(fixture.git("cat-file", "-t", `refs/tags/${fixture.tag}`), "tag");
            assert.equal(
                fixture.git("for-each-ref", "--format=%(contents)", `refs/tags/${fixture.tag}`),
                `Release ${fixture.tag}\n\nMaintenance release.`,
            );
            assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
            assert.equal(fixture.git("status", "--porcelain"), "");
        });

        test(`${runner.name} ${platform} previews without mutation and prepares an annotated release with only Unreleased notes`, { skip }, (t) => {
            const fixture = createReleaseFixture(t, platform, "### Fixed\n- New release fix.", runner);

            const preview = fixture.run(true);
            assert.match(preview, /Fixed:\s+- New release fix\./);
            assert.doesNotMatch(preview, /Previously released fix/);
            assert.equal(readFileSync(fixture.changelog, "utf8"), fixture.original);
            assert.equal(fixture.git("status", "--porcelain"), "");
            assert.equal(fixture.git("rev-parse", "HEAD"), fixture.head);
            assert.equal(fixture.git("tag", "--list"), "");

            fixture.run();
            assert.equal(fixture.git("cat-file", "-t", `refs/tags/${fixture.tag}`), "tag");
            assert.equal(fixture.git("rev-list", "-n", "1", fixture.tag), fixture.git("rev-parse", "HEAD"));
            assert.match(fixture.git("for-each-ref", "--format=%(contents)", `refs/tags/${fixture.tag}`), /Fixed:\s+- New release fix\./);
            assert.doesNotMatch(fixture.git("for-each-ref", "--format=%(contents)", `refs/tags/${fixture.tag}`), /Previously released fix/);
            assert.match(readFileSync(fixture.changelog, "utf8"), /## (?:(?:v2\.1\.0\.1-mac)|(?:\[v2\.1\.1-windows\])|(?:0\.3\.0)) - \d{4}-\d{2}-\d{2}/);
            assert.match(readFileSync(fixture.changelog, "utf8"), /Previously released fix/);
            assert.equal(fixture.git("status", "--porcelain"), "");
        });
    }
}
