#!/usr/bin/env node
/**
 * 构建前同步脚本：
 * 将已验收效果包在 published/<slug>/ 下的静态分发文件（.mkfx、cover.webp、preview*.webm）
 * 镜像到 public/files/<slug>/，供 Astro 静态导出与 App 直接拉取；
 * public/files/ 本身不入 Git，避免仓库内重复存储二进制文件。
 */
import fs from 'node:fs';
import path from 'node:path';

const rootDir = process.cwd();
const packagesDir = path.join(rootDir, 'packages');
const publishedRoot = path.join(rootDir, 'published');
const targetRoot = path.join(rootDir, 'public', 'files');

fs.rmSync(targetRoot, { recursive: true, force: true });

if (!fs.existsSync(packagesDir) || !fs.existsSync(publishedRoot)) {
	console.log('[sync-assets] 当前尚无已发布效果包，跳过静态产物同步。');
	process.exit(0);
}

let syncedPackages = 0;
let syncedFiles = 0;

for (const entry of fs.readdirSync(packagesDir, { withFileTypes: true })) {
	if (!entry.isDirectory()) continue;
	const marketPath = path.join(packagesDir, entry.name, 'market.json');
	if (!fs.existsSync(marketPath)) continue;

	const meta = JSON.parse(fs.readFileSync(marketPath, 'utf-8'));
	if (!meta.verified) continue;

	const slug = meta.slug;
	const pubDir = path.join(publishedRoot, slug);
	if (!fs.existsSync(pubDir)) {
		throw new Error(`[sync-assets] 已验收效果包 "${slug}" 缺少发布目录：${pubDir}`);
	}

	const allowedFiles = [
		`${slug}.mkfx`,
		'cover.webp',
		'preview.webm',
		'preview-transparent.webm',
	];

	const destDir = path.join(targetRoot, slug);
	fs.mkdirSync(destDir, { recursive: true });

	for (const fileName of allowedFiles) {
		const src = path.join(pubDir, fileName);
		if (!fs.existsSync(src)) continue;
		fs.copyFileSync(src, path.join(destDir, fileName));
		syncedFiles++;
	}

	syncedPackages++;
}

console.log(`[sync-assets] 已同步 ${syncedPackages} 个效果包（共 ${syncedFiles} 个静态文件）至 public/files/`);
