import { execFileSync } from 'node:child_process';
import { randomBytes } from 'node:crypto';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import assert from 'node:assert/strict';

function fixture(t) {
    const cwd = mkdtempSync(join(tmpdir(), 'ci-cache-test-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    const script = fileURLToPath(new URL('ci_cache.mjs', import.meta.url));
    const env = { ...process.env, RUNNER_TEMP: cwd, UNITY_CACHE_KEY: randomBytes(32).toString('hex'),
                  EDITOR_HASH: '6000', DEPENDENCIES_HASH: 'packages', SHADER_HASH: 'graphics',
                  GITHUB_OUTPUT: join(cwd, 'out') };
    const run = (op, kind = 'library', options = {}) => {
        writeFileSync(env.GITHUB_OUTPUT, '');
        const log = execFileSync(process.execPath, [script, op, kind], {
            cwd, encoding: 'utf8', env: { ...env, CACHE_ID: kind + '-win64-v1-test', ...options }
        });
        assert.ok(!log.includes(env.UNITY_CACHE_KEY) && !log.includes('private-data'));
        return Object.fromEntries(readFileSync(env.GITHUB_OUTPUT, 'utf8').trim().split('\n').filter(Boolean)
            .map(line => line.split('=')));
    };
    return { cwd, run };
}

test('Editor revision and key rotation invalidate both caches, lock changes only the Library', t => {
    const { run } = fixture(t);
    const original = run('keys');
    assert.ok(original.editor && original.library);
    for (const options of [{ EDITOR_HASH: 'other' }, { UNITY_CACHE_KEY: randomBytes(32).toString('hex') },
                           { GITHUB_REPOSITORY_ID: 'different-repository' }]) {
        const other = run('keys', 'library', options);
        assert.notEqual(other.editor, original.editor);
        assert.notEqual(other.library, original.library);
    }
    const changed = run('keys', 'library', { DEPENDENCIES_HASH: 'next' });
    assert.equal(changed.editor, original.editor);
    assert.notEqual(changed.library, original.library);
    assert.notEqual(changed.shader_prefix, original.shader_prefix);
    const partial = run('keys', 'library', { TARGETS: 'ShinanoOptimized' });
    assert.equal(partial.library, original.library);
    assert.equal(partial.shader_prefix, original.shader_prefix);
    assert.notEqual(partial.shaders, original.shaders);
    assert.notEqual(run('keys', 'library', { SHADER_HASH: 'new' }).shader_prefix, original.shader_prefix);
    assert.deepEqual(run('keys', 'library', { UNITY_CACHE_KEY: '' }), {});
});

test('Editor keys need no downloaded project files and stay compatible with project keys', t => {
    const { run } = fixture(t);
    const { editor, ...project } = run('keys');
    const empty = { DEPENDENCIES_HASH: '', SHADER_HASH: '' };
    assert.deepEqual(run('keys', 'editor', empty), { editor });
    assert.deepEqual(run('keys', 'project'), project);
    assert.deepEqual(run('keys', 'project', empty), {});
    assert.deepEqual(run('keys', 'editor', { UNITY_CACHE_KEY: '' }), {});
    assert.deepEqual(run('keys', 'editor', { EDITOR_HASH: '' }), {});
});

test('only authenticated import data is restored and a bad cache leaves a cold project', t => {
    const { cwd, run } = fixture(t);
    const root = join(cwd, 'Library');
    mkdirSync(join(root, 'Artifacts'), { recursive: true });
    mkdirSync(join(root, 'ShaderCache/shader'), { recursive: true });
    writeFileSync(join(root, 'ShaderCache/shader/compiled'), 'variant');
    writeFileSync(join(root, 'Artifacts/private.log'), 'private-data');
    writeFileSync(join(root, 'Artifacts/bundle.vrca'), 'private-data');
    for (const file of ['ArtifactDB', 'SourceAssetDB', 'LibraryFormatVersion.txt', 'Artifacts/private-data', 'unrelated']) {
        writeFileSync(join(root, file), 'payload');
    }
    assert.equal(run('save').saved, 'true');
    const shaderID = run('keys').shaders;
    assert.equal(run('save', 'shaders', { CACHE_ID: shaderID }).saved, 'true');
    renameSync(root, root + '-original');
    const blob = join(cwd, 'Builds/ActionCache/library.bin');
    const valid = readFileSync(blob);
    const tampered = Buffer.from(valid);
    tampered[20] ^= 1;
    for (const [data, options] of [[tampered], [valid.subarray(0, 4)], [valid, { CACHE_ID: 'library-win64-v1-other' }]]) {
        writeFileSync(blob, data);
        assert.deepEqual(run('restore', 'library', options), {});
        assert.ok(!existsSync(root));
    }
    writeFileSync(blob, valid);
    assert.equal(run('restore').restored, 'true');
    assert.equal(readFileSync(join(root, 'Artifacts/private-data'), 'utf8'), 'payload');
    assert.ok(!existsSync(join(root, 'unrelated')));
    assert.ok(!existsSync(join(root, 'Artifacts/private.log')));
    assert.ok(!existsSync(join(root, 'Artifacts/bundle.vrca')));
    assert.ok(!existsSync(join(root, 'ShaderCache')));
    assert.equal(run('restore', 'shaders', { CACHE_ID: shaderID }).restored, 'true');
    assert.equal(readFileSync(join(root, 'ShaderCache/shader/compiled'), 'utf8'), 'variant');
    assert.ok(!existsSync(blob));
});

test('Editor snapshots contain only the installed Editor before activation', t => {
    const { cwd, run } = fixture(t);
    const root = join(cwd, 'UnityEditor');
    const upm = join(root, 'Editor/Data/Resources/PackageManager');
    mkdirSync(join(upm, 'Editor'), { recursive: true });
    mkdirSync(join(upm, 'ProjectTemplates'));
    mkdirSync(join(cwd, 'Packages'));
    writeFileSync(join(cwd, 'Packages/packages-lock.json'), JSON.stringify({ dependencies: { used: { version: '1' } } }));
    writeFileSync(join(upm, 'Editor/used-1.tgz'), 'required');
    writeFileSync(join(upm, 'Editor/unused-2.tgz'), 'unused');
    writeFileSync(join(upm, 'ProjectTemplates/sample'), 'template');
    writeFileSync(join(root, 'Editor/Unity.exe'), 'pinned');
    writeFileSync(join(root, 'activation.log'), 'private-data');
    assert.equal(run('save', 'editor').saved, 'true');
    renameSync(root, root + '-original');
    assert.equal(run('restore', 'editor').restored, 'true');
    assert.equal(readFileSync(join(root, 'Editor/Unity.exe'), 'utf8'), 'pinned');
    assert.equal(readFileSync(join(upm, 'Editor/used-1.tgz'), 'utf8'), 'required');
    assert.ok(!existsSync(join(upm, 'Editor/unused-2.tgz')));
    assert.ok(!existsSync(join(upm, 'ProjectTemplates/sample')));
    assert.ok(!existsSync(join(root, 'activation.log')));
});
