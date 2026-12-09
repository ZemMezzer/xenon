import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { createRepository, git, impact, withFile } from './impact-test-repository.mjs';

const stage7 = '4671eb3e49274d4973fb867682f6282497c595bd';
const pointerFix = 'ec8ed770ccc8cd70435158c5dd1fa7c7e38e7c91';
const epicBase = '54aed2c212e8347a6db4fae5bf83c15e08cb5f4b';
const recordPath = 'xenon/engineering/change-impact/contextual-keyword-completion.json';
const record = readFileSync(new URL('./change-impact/contextual-keyword-completion.json', import.meta.url), 'utf8');

function repository(t) {
    const cwd = createRepository(t);
    const here = fileURLToPath(new URL('.', import.meta.url));
    const objects = git(here, ['rev-parse', '--path-format=absolute', '--git-path', 'objects']);
    writeFileSync(join(cwd, '.git', 'objects', 'info', 'alternates'), objects.replaceAll('\\', '/') + '\n');
    return cwd;
}

test('the historical raw pointer fix requires review with the same AST vocabulary', t => {
    const cwd = repository(t);
    const paths = git(cwd, ['diff', '--name-only', pointerFix + '^', pointerFix]).split('\n');
    assert(paths.includes('xenon/src/Xenon.Compiler/Semantics/FunctionBodyBinder.cs'));
    assert(!paths.some(path => path.startsWith('xenon/src/Xenon.Compiler/Syntax/')));
    const patch = git(cwd, ['diff', pointerFix + '^', pointerFix, '--', 'xenon/src/Xenon.Compiler/Semantics/FunctionBodyBinder.cs']);
    assert.match(patch, /^\+.*BoundUnaryExpression.*SyntaxKind\.StarToken.*=> true,/m);
    const rejected = impact(cwd, pointerFix + '^', pointerFix);
    assert.notEqual(rejected.status, 0);
    assert.match(rejected.output, /Missing impact declaration for xenon\/src\//);
    const binder = 'xenon/src/Xenon.Compiler/Semantics/FunctionBodyBinder.cs';
    const binderOnly = withFile(cwd, pointerFix + '^', binder, execFileSync('git', ['show', pointerFix + ':' + binder], { cwd }));
    const isolated = impact(cwd, pointerFix + '^', binderOnly);
    assert.notEqual(isolated.status, 0);
    assert.match(isolated.output, /Missing impact declaration for .*FunctionBodyBinder\.cs/);
});

test('the Stage 7 compiler, typed service, and stdio evidence covers its exact changed blobs', t => {
    const cwd = repository(t);
    const base = stage7 + '^';
    const rejected = impact(cwd, base, stage7);
    assert.notEqual(rejected.status, 0);
    assert.match(rejected.output, /Missing impact declaration for xenon\/src\//);
    const inventory = impact(cwd, base, stage7, true);
    assert.equal(inventory.status, 0, inventory.output);
    assert.deepEqual(JSON.parse(inventory.output), JSON.parse(record).changes);
    const reviewed = withFile(cwd, stage7, recordPath, record);
    const accepted = impact(cwd, base, reviewed);
    assert.equal(accepted.status, 0, accepted.output);
});

test('the whole hardening range requires both protocol changes and contextual completion', t => {
    const cwd = repository(t);
    let reviewed = withFile(cwd, stage7, recordPath, record);
    const completionOnly = impact(cwd, epicBase, reviewed);
    assert.notEqual(completionOnly.status, 0);
    assert.match(completionOnly.output, /Missing impact declaration for .*Xenon\.LanguageServer/);

    for (const name of ['inferred-local-inlay-hints', 'document-symbol-negotiation']) {
        const json = readFileSync(new URL(`./change-impact/${name}.json`, import.meta.url), 'utf8');
        const { base, revision, changes } = JSON.parse(json);
        const inventory = impact(cwd, base, revision, true);
        assert.equal(inventory.status, 0, inventory.output);
        assert.deepEqual(JSON.parse(inventory.output), changes);
        reviewed = withFile(cwd, reviewed, 'xenon/engineering/change-impact/' + name + '.json', json);
        if (name === 'inferred-local-inlay-hints') {
            // Hints touched both files previously changed for hierarchical document symbols.
            // Their Stage 6 before IDs alone cannot account for the Stage 5 transition.
            const missingOutline = impact(cwd, epicBase, reviewed);
            assert.notEqual(missingOutline.status, 0);
            assert.match(missingOutline.output, /Missing impact declaration for .*LanguageServerSession\.cs/);
        }
    }
    const complete = impact(cwd, epicBase, reviewed);
    assert.equal(complete.status, 0, complete.output);
    assert.match(complete.output, /12 source paths and 3 declarations/);
});

test('the first-parent release diff includes the unification preceding the hardening records', t => {
    const cwd = repository(t);
    const merge = '5a5def8a94bd9464b8aa848e01aaf1fd9436bb43';
    const base = merge + '^1';
    const original = impact(cwd, base, merge);
    assert.notEqual(original.status, 0);
    assert.match(original.output, /Missing impact declaration for xenon\/src\/Xenon\.Compiler\/Compilation\.cs/);

    const name = 'change-impact/language-services-unification.json';
    const json = readFileSync(new URL(name, import.meta.url), 'utf8');
    const declaration = JSON.parse(json);
    const inventory = impact(cwd, base, epicBase, true);
    assert.equal(inventory.status, 0, inventory.output);
    assert.deepEqual(declaration.changes, JSON.parse(inventory.output));
    const reviewed = withFile(cwd, merge, 'xenon/engineering/' + name, json);
    const complete = impact(cwd, base, reviewed);
    assert.equal(complete.status, 0, complete.output);
    assert.match(complete.output, /66 source paths and 9 declarations/);
});
