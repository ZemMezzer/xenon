import assert from 'node:assert/strict';
import test from 'node:test';
import { createRepository, git, impact, withFile } from './impact-test-repository.mjs';

const binder = 'xenon/src/Xenon.Compiler/Semantics/FunctionBodyBinder.cs';
const declaration = 'xenon/engineering/change-impact/binder-comment.json';
const source = `class Binder
{
    bool IsValueCopySource(BoundExpression source) => source switch
    {
        BoundIndexExpression => true,
        _ => false,
    };
}
`;

test('a new pointer-copy rule using existing syntax requires an impact review', t => {
    const cwd = createRepository(t);
    const base = withFile(cwd, null, binder, source);
    const changed = source.replace('        _ => false,', '        BoundUnaryExpression { OperatorKind: SyntaxKind.StarToken } => true,\n        _ => false,');
    const head = withFile(cwd, base, binder, changed);
    assert.equal(git(cwd, ['diff', '--name-only', base, head]), binder);
    const rejected = impact(cwd, base, head);
    assert.notEqual(rejected.status, 0);
    assert.match(rejected.output, /FunctionBodyBinder\.cs/);
});

test('a trailing comment has a separately reviewed no-impact rationale bound to its bytes', t => {
    const cwd = createRepository(t);
    const base = withFile(cwd, null, binder, source);
    const commentOnly = source + '// Binder documentation probe.\n';
    const edited = withFile(cwd, base, binder, commentOnly);
    const inventory = impact(cwd, base, edited, true);
    assert.equal(inventory.status, 0, inventory.output);
    const changes = JSON.parse(inventory.output);
    assert.equal(changes.length, 1);
    assert.equal(changes[0].path, binder);
    const decision = {
        version: 1,
        base,
        changes,
        noLanguageBehaviorImpact: 'The only addition is a trailing line comment after the binder class closing brace. All binding rules and executable statements are identical.',
    };
    const reviewed = withFile(cwd, edited, declaration, JSON.stringify(decision));
    const accepted = impact(cwd, base, reviewed);
    assert.equal(accepted.status, 0, accepted.output);

    const changed = withFile(cwd, reviewed, binder, commentOnly.replace('BoundIndexExpression => true', 'BoundIndexExpression => false'));
    const stale = impact(cwd, base, changed);
    assert.notEqual(stale.status, 0);
    assert.match(stale.output, /FunctionBodyBinder\.cs/);
});
