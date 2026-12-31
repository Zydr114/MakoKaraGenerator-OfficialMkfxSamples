#!/usr/bin/env node
/**
 * 本地发布流水线：调用 MakoKaraGenerator-MkfxDevKit 的 `mkfx` CLI，
 * 将 packages/<PackageDir>/ 编译检查、工坊验收、确定性打包、导出元数据并渲染预览素材，
 * 写入 published/<slug>/ 供静态市场站点与 App 目录接口消费。
 *
 * 用法：
 *   pnpm run publish:pkg <PackageDir> [--skip-verify] [--with-transparent] [--mkfx <路径>]
 */
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { archiveRequirements } from '../src/lib/archive-requirements.ts';

function parseArgs(argv) {
	const flags = new Set();
	const options = new Map();
	const positionals = [];

	for (let i = 0; i < argv.length; i++) {
		const arg = argv[i];
		if (arg === '--mkfx' || arg === '--size' || arg === '--fps') {
			const val = argv[++i];
			if (!val) throw new Error(`选项 ${arg} 缺少参数值`);
			options.set(arg, val);
		} else if (arg.startsWith('--')) {
			flags.add(arg);
		} else {
			positionals.push(arg);
		}
	}

	return { flags, options, positionals };
}

function resolveMkfxBinary(explicitPath) {
	const candidates = [
		explicitPath,
		process.env.MKFX_BIN,
		path.resolve(process.cwd(), '../MakoKaraGenerator-MkfxDevKit/release/linux-x64/mkfx'),
		'mkfx',
	].filter(Boolean);

	for (const candidate of candidates) {
		if (candidate === 'mkfx') {
			try {
				execFileSync('mkfx', ['--version'], { stdio: 'ignore', timeout: 10_000 });
				return 'mkfx';
			} catch {
				continue;
			}
		}
		if (fs.existsSync(candidate)) {
			return candidate;
		}
	}

	throw new Error(
		'未找到 mkfx 可执行文件。请先安装 MakoKaraGenerator-MkfxDevKit，或通过 --mkfx <路径> / MKFX_BIN 指定。',
	);
}

function runMkfx(bin, args, { captureStdout = false, timeoutMs = 300_000 } = {}) {
	const display = `${path.basename(bin)} ${args.join(' ')}`;
	console.log(`\n> ${display}`);
	return execFileSync(bin, args, {
		encoding: 'utf-8',
		stdio: captureStdout ? ['ignore', 'pipe', 'inherit'] : 'inherit',
		timeout: timeoutMs,
	});
}

function main() {
	const { flags, options, positionals } = parseArgs(process.argv.slice(2));
	if (flags.has('--help') || positionals.length !== 1) {
		console.log(`用法：pnpm run publish:pkg <PackageDir> [选项]

选项：
  --skip-verify        跳过 mkfx verify --workshop --strict（仅限调试）
  --with-transparent   额外渲染透明通道预览视频 preview-transparent.webm
  --size <WxH>         预览视频尺寸（默认 640x360）
  --fps <帧率>         预览视频帧率（默认 30）
  --mkfx <路径>        显式指定 mkfx CLI 可执行文件路径`);
		process.exit(flags.has('--help') ? 0 : 1);
	}

	const dirName = positionals[0].replace(/^packages\/|\/+$/g, '');
	const rootDir = process.cwd();
	const pkgDir = path.join(rootDir, 'packages', dirName);
	const marketPath = path.join(pkgDir, 'market.json');

	if (!fs.existsSync(pkgDir)) {
		throw new Error(`效果包源码目录不存在：${pkgDir}`);
	}
	if (!fs.existsSync(marketPath)) {
		throw new Error(`缺少市场元数据文件：${marketPath}（请参考 schemas/market.schema.json）`);
	}

	const market = JSON.parse(fs.readFileSync(marketPath, 'utf-8'));
	if (!market.slug || !/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(market.slug)) {
		throw new Error(`market.json 中的 slug 无效：${market.slug}`);
	}

	const mkfxBin = resolveMkfxBinary(options.get('--mkfx'));
	const pubDir = path.join(rootDir, 'published', market.slug);
	const archivePath = path.join(pubDir, `${market.slug}.mkfx`);
	const size = options.get('--size') || '640x360';
	const fps = options.get('--fps') || '30';

	fs.mkdirSync(pubDir, { recursive: true });

	if (!flags.has('--skip-verify')) {
		runMkfx(mkfxBin, ['verify', pkgDir, '--workshop', '--strict'], { timeoutMs: 300_000 });
	}

	// 检查失败时保留原先可用的归档和元数据。
	const staging = fs.mkdtempSync(path.join(os.tmpdir(), 'mkfx-pack-'));
	try {
		const stagedArchive = path.join(staging, path.basename(archivePath));
		runMkfx(mkfxBin, ['pack', pkgDir, '--refresh', '--strict', '-o', stagedArchive]);
		const inspectPayload = JSON.parse(runMkfx(mkfxBin, ['inspect', stagedArchive, '--json'], { captureStdout: true }));
		archiveRequirements(path.join(pkgDir, 'package', 'manifest.json'), stagedArchive, inspectPayload);
		delete inspectPayload.sourcePath;
		fs.copyFileSync(stagedArchive, archivePath);
		fs.writeFileSync(path.join(pubDir, 'inspect.json'), JSON.stringify(inspectPayload, null, 2) + '\n', 'utf-8');
	} finally {
		fs.rmSync(staging, { recursive: true, force: true });
	}

	runMkfx(mkfxBin, [
		'preview',
		pkgDir,
		'--format',
		'webm',
		'--size',
		size,
		'--fps',
		fps,
		'-o',
		pubDir,
	]);

	if (flags.has('--with-transparent')) {
		const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'mkfx-transparent-'));
		try {
			runMkfx(mkfxBin, [
				'preview',
				pkgDir,
				'--format',
				'webm',
				'--transparent',
				'--no-cover',
				'--size',
				size,
				'--fps',
				fps,
				'-o',
				tmpDir,
			]);
			const src = path.join(tmpDir, 'preview.webm');
			if (fs.existsSync(src)) {
				fs.copyFileSync(src, path.join(pubDir, 'preview-transparent.webm'));
			}
		} finally {
			fs.rmSync(tmpDir, { recursive: true, force: true });
		}
	}

	console.log(`\n[publish-package] 完成！发布产物已写入 published/${market.slug}/`);
	if (!market.verified) {
		console.log(
			'[publish-package] 提示：当前 market.json 中 verified 为 false，人工确认预览通过后请改为 true 再执行 pnpm build。',
		);
	}
}

try {
	main();
} catch (error) {
	console.error(`\n[publish-package] 失败：${error instanceof Error ? error.message : String(error)}`);
	process.exit(1);
}
