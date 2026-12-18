// Only authenticated archives leave this machine. Never extract before GCM verification.
import { execFileSync } from 'node:child_process';
import { createCipheriv, createDecipheriv, createHash, randomBytes } from 'node:crypto';
import { createReadStream, createWriteStream, existsSync } from 'node:fs';
import { appendFile, mkdir, mkdtemp, open, readdir, readFile, rename, rm, stat, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { pipeline } from 'node:stream/promises';
import { setTimeout as delay } from 'node:timers/promises';

const { RUNNER_TEMP, GITHUB_OUTPUT, CACHE_ID } = process.env;
const secret = process.env.UNITY_CACHE_KEY || '';
delete process.env.UNITY_CACHE_KEY;
const key = /^[a-f0-9]{64}$/i.test(secret) ? Buffer.from(secret, 'hex') : null;
const [command, kind] = process.argv.slice(2);
const output = (name, value) => appendFile(GITHUB_OUTPUT, name + '=' + value + '\n');
const nonceLength = 12, tagLength = 16;
let stage = 'setup';

async function editorExclusions(root, scratch) {
    // A checkout never creates a project. Keep the registry tarballs used by this lock and
    // all built-in packages, but omit unrelated offline packages and new-project templates.
    const upm = 'Editor/Data/Resources/PackageManager';
    const directory = upm + '/Editor';
    if (!existsSync(join(root, directory))) return [];
    const lock = JSON.parse(await readFile('Packages/packages-lock.json', 'utf8'));
    const pinned = new Set(Object.entries(lock.dependencies).map(([name, p]) => name + '-' + p.version + '.tgz'));
    const unused = (await readdir(join(root, directory))).filter(file => file.endsWith('.tgz') && !pinned.has(file));
    const exclude = join(scratch, 'exclude.txt');
    await writeFile(exclude, [upm + '/ProjectTemplates', ...unused.map(file => directory + '/' + file)].join('\n') + '\n');
    return ['-X', exclude];
}

async function save(root, paths, scratch, archive, blob) {
    stage = 'archive';
    const exclude = kind === 'editor' ? await editorExclusions(root, scratch)
        : ['--exclude=*.log', '--exclude=*.log.json', '--exclude=*.traceevents',
           '--exclude=*.vrca', '--exclude=*.ulf', '--exclude=.git'];
    execFileSync('tar', ['--zstd', '-cf', archive, ...exclude, '-C', root, ...paths], { stdio: 'ignore' });
    stage = 'encrypt';
    const nonce = randomBytes(nonceLength);
    const cipher = createCipheriv('aes-256-gcm', key, nonce);
    cipher.setAAD(Buffer.from(CACHE_ID));
    await writeFile(blob, nonce, { flag: 'wx' });
    await pipeline(createReadStream(archive), cipher, createWriteStream(blob, { flags: 'a' }));
    await appendFile(blob, cipher.getAuthTag());
    await output('saved', 'true');
}

async function restore(root, required, archive, blob) {
    stage = 'authenticate';
    const handle = await open(blob, 'r');
    const nonce = Buffer.alloc(nonceLength), tag = Buffer.alloc(tagLength);
    const last = (await handle.stat()).size - tagLength;
    try {
        if (last <= nonceLength) throw new Error('Truncated cache');
        await handle.read(nonce, 0, nonceLength, 0);
        await handle.read(tag, 0, tagLength, last);
    } finally {
        await handle.close();
    }
    const decipher = createDecipheriv('aes-256-gcm', key, nonce);
    decipher.setAAD(Buffer.from(CACHE_ID));
    decipher.setAuthTag(tag);
    await pipeline(createReadStream(blob, { start: nonceLength, end: last - 1 }),
                   decipher, createWriteStream(archive, { flags: 'wx' }));
    // Extract alongside the destination so even an interrupted restore cannot leave a partial Library.
    stage = 'extract';
    const staging = await mkdtemp(root + '-restore-');
    try {
        execFileSync('tar', ['-xf', archive, '-C', staging], { stdio: 'ignore' });
        stage = 'validate';
        if (!required.every(p => existsSync(join(staging, p)))) throw new Error('Incomplete cache');
        stage = 'install';
        // A Windows indexer or scanner can hold handles immediately after tar exits.
        for (let retry = 0; ; retry++) {
            try {
                await rename(staging, root);
                break;
            } catch (error) {
                if (!['EPERM', 'EBUSY', 'EACCES'].includes(error.code) || retry >= 8) throw error;
                console.log('Retrying cache installation after a temporary file lock');
                await delay(250 * (retry + 1));
            }
        }
    } finally {
        await rm(staging, { recursive: true, force: true, maxRetries: 4 });
    }
    await output('restored', 'true');
}

async function main() {
    if (!key) {
        console.log('::warning::Set UNITY_CACHE_KEY to 32 random bytes in hex to enable caching. Continuing cold.');
        return;
    }
    if (command === 'keys') {
        const id = createHash('sha256').update(key).digest('hex').slice(0, 16);
        const version = process.env.EDITOR_HASH, dependencies = process.env.DEPENDENCIES_HASH;
        if (!version) throw new Error('Missing Editor version');
        const repository = process.env.GITHUB_REPOSITORY_ID || 'local';
        const scope = createHash('sha256').update(repository).digest('hex').slice(0, 16);
        const prefix = 'win64-v1-' + scope + '-' + id + '-' + version;
        if (kind === 'editor') {
            await output('editor', 'editor-' + prefix);
            return;
        }
        if (!dependencies || !process.env.SHADER_HASH) throw new Error('Missing project cache inputs');
        if (kind !== 'project') await output('editor', 'editor-' + prefix);
        await output('library', 'library-' + prefix + '-' + dependencies);
        // A successful run for another selection can seed this one. Unity validates the variants.
        const shaders = 'shaders-' + prefix + '-' + dependencies + '-' + process.env.SHADER_HASH + '-';
        const selection = createHash('sha256').update(process.env.TARGETS || 'all').digest('hex').slice(0, 16);
        await output('shader_prefix', shaders);
        await output('shaders', shaders + selection);
        return;
    }
    if (!['editor', 'library', 'shaders'].includes(kind) || !CACHE_ID?.startsWith(kind + '-win64-v1-')) {
        throw new Error('Unexpected cache ID');
    }
    const roots = { editor: join(RUNNER_TEMP, 'UnityEditor'), library: resolve('Library'),
                    shaders: resolve('Library/ShaderCache') };
    const root = roots[kind];
    const required = { editor: ['Editor/Unity.exe'], shaders: ['shader'],
                       library: ['Artifacts', 'ArtifactDB', 'SourceAssetDB', 'LibraryFormatVersion.txt'] }[kind];
    const optional = ['Bee', 'ScriptAssemblies', 'BurstCache', 'PackageCache'];
    const directory = resolve('Builds/ActionCache');
    const blob = join(directory, kind + '.bin');
    await mkdir(directory, { recursive: true });
    const scratch = await mkdtemp(join(RUNNER_TEMP, 'unity-cache-'));
    const archive = join(scratch, 'cache.tar.zst');
    try {
        if (command === 'save') {
            if (!required.every(p => existsSync(join(root, p)))) throw new Error('Incomplete source');
            const paths = { editor: ['Editor'], shaders: ['.'],
                            library: [...required, ...optional.filter(p => existsSync(join(root, p)))] }[kind];
            await save(root, paths, scratch, archive, blob);
        } else if (command === 'restore') {
            await restore(root, required, archive, blob);
        } else {
            throw new Error('Unknown cache operation');
        }
        console.log(kind, command, Math.ceil((await stat(blob)).size / 1024 ** 2), 'MiB');
    } finally {
        await rm(scratch, { recursive: true, force: true });
        if (command === 'restore') await rm(blob, { force: true });
    }
}

main().catch(error => {
    // No tar diagnostics, paths, credentials, or private file names in the Actions log.
    const reason = /^[A-Z_]+$/.test(error.code) ? error.code : Number.isInteger(error.status) ? error.status : 'failed';
    console.log('::warning::Unity cache ' + command + ' failed at ' + stage + ' (' + reason + '). Continuing cold.');
});
