import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('./change-impact.mjs', import.meta.url));

export function git(cwd, args, input) {
    return execFileSync('git', args, { cwd, input, encoding: 'utf8', stdio: ['pipe', 'pipe', 'pipe'] }).trimEnd();
}

export function createRepository(t) {
    const cwd = mkdtempSync(join(tmpdir(), 'xenon-impact-test-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    git(cwd, ['init', '--quiet']);
    return cwd;
}

export function impact(cwd, base, head, changes = false) {
    const result = spawnSync(process.execPath, [script, ...(changes ? ['--changes'] : []), base, head],
        { cwd, encoding: 'utf8' });
    assert.ifError(result.error);
    const output = result.stdout + result.stderr;
    assert.notEqual(result.status, null, output);
    return { status: result.status, output };
}

export function withFile(cwd, parent, path, content) {
    git(cwd, ['read-tree', ...(parent ? [parent] : ['--empty'])]);
    const blob = git(cwd, ['hash-object', '-w', '--stdin'], content);
    git(cwd, ['update-index', '--add', '--cacheinfo', `100644,${blob},${path}`]);
    const tree = git(cwd, ['write-tree']);
    return git(cwd, ['-c', 'user.name=Xenon Tests', '-c', 'user.email=xenon-tests@example.invalid',
        'commit-tree', tree, ...(parent ? ['-p', parent] : []), '-m', 'Temporary impact regression tree']);
}
