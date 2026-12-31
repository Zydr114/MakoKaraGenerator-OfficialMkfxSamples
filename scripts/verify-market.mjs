#!/usr/bin/env node
/**
 * 市场数据、检索回归与最终静态产物校验脚本。
 *
 * 校验内容：
 * 1. data/taxonomy.json 与 data/collections.json 规范性（ID、别名歧义、空选集、重复成员、未知引用、未验收包）
 * 2. packages/* /market.json 与 published/* 产物一致性（uses、looks、transparentSafe、媒体）
 * 3. tests/fixtures/query-cases.json 全部检索/筛选回归样本（直接调用 src/lib/query.ts）
 * 4. dist/api/v1/catalog.json 与全部 dist/api/v1/packages/<slug>.json 及详情页 HTML 一致性
 */
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { archiveRequirements, checkedRequirements } from '../src/lib/archive-requirements.ts';
import { buildQueryIndex, formatRequireFacetLabel, runMarketQuery, sdkApiHint } from '../src/lib/query.ts';

const ROOT = process.cwd();
const SLUG_RE = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const TERM_ID_RE = /^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/;

function readJson(filePath) {
	return JSON.parse(fs.readFileSync(filePath, 'utf-8'));
}

function norm(s) {
	return s.normalize('NFKC').toLowerCase().trim().replace(/\s+/g, ' ');
}

function verifySdkApiRequirements() {
	const marker = 'sdk.api.2.10.r1';
	const legacy = ['line.opacity'];
	const current = [marker, 'line.opacity', 'future.feature'];
	assert.deepEqual(checkedRequirements(legacy, legacy, 'legacy'), legacy);
	assert.equal(sdkApiHint(legacy), undefined);
	assert.deepEqual(checkedRequirements([...current].reverse(), current, 'current'), current);
	assert.match(sdkApiHint(current), /SDK 2\.10 API r1/);
	assert.match(sdkApiHint(['sdk.api.2.10.r2']), /sdk\.api\.2\.10\.r2/);
	assert.equal(formatRequireFacetLabel('future.feature'), 'future.feature');
	assert.equal(formatRequireFacetLabel('constructor'), 'constructor');
	for (const invalid of [undefined, null, [marker, null], [''], current.slice(1), current.slice(0, 2), [...current, marker]]) {
		assert.throws(() => checkedRequirements(current, invalid, 'missing'), /requires/);
	}
}

function verifyTaxonomyAndCollections() {
	const taxonomyPath = path.join(ROOT, 'data', 'taxonomy.json');
	const collectionsPath = path.join(ROOT, 'data', 'collections.json');
	const taxonomy = readJson(taxonomyPath);
	const collections = readJson(collectionsPath);

	const seenWords = new Map();
	for (const group of ['uses', 'looks']) {
		assert.ok(taxonomy[group] && typeof taxonomy[group] === 'object', `缺少词表分组 ${group}`);
		const entries = Object.entries(taxonomy[group]);
		assert.ok(entries.length > 0, `词表分组 ${group} 不能为空`);
		for (const [id, term] of entries) {
			assert.match(id, TERM_ID_RE, `无效词 ID: ${group}.${id}`);
			assert.ok(typeof term.label === 'string' && term.label.trim().length > 0, `缺少 label: ${group}.${id}`);
			assert.ok(Array.isArray(term.aliases), `aliases 必须为数组: ${group}.${id}`);
			const local = new Set();
			for (const word of [term.label, ...term.aliases]) {
				const n = norm(word);
				assert.ok(n.length > 0, `空别名: ${group}.${id}`);
				assert.ok(!local.has(n), `词条内部重复别名: ${group}.${id} -> ${word}`);
				local.add(n);
				const prev = seenWords.get(n);
				assert.ok(!prev || prev === `${group}.${id}`, `别名歧义: "${word}" 同时映射 ${prev} 与 ${group}.${id}`);
				seenWords.set(n, `${group}.${id}`);
			}
		}
	}

	const packagesDir = path.join(ROOT, 'packages');
	const publishedSlugs = new Set();
	const unverifiedSlugs = new Set();
	const marketBySlug = new Map();
	const seenPkgIds = new Set();

	for (const entry of fs.readdirSync(packagesDir, { withFileTypes: true })) {
		if (!entry.isDirectory()) continue;
		const marketPath = path.join(packagesDir, entry.name, 'market.json');
		if (!fs.existsSync(marketPath)) continue;
		const meta = readJson(marketPath);
		assert.match(meta.slug, SLUG_RE, `无效 slug: ${marketPath}`);
		assert.ok(!marketBySlug.has(meta.slug), `重复 slug: ${meta.slug}`);
		assert.ok(!seenPkgIds.has(meta.packageId), `重复 packageId: ${meta.packageId}`);
		seenPkgIds.add(meta.packageId);
		marketBySlug.set(meta.slug, { dirName: entry.name, meta });

		if (!meta.verified) {
			unverifiedSlugs.add(meta.slug);
			continue;
		}

		assert.equal(typeof meta.transparentSafe, 'boolean', `官方已上架包缺少显式布尔 transparentSafe: ${meta.slug}`);
		assert.ok(Array.isArray(meta.uses) && meta.uses.length > 0, `官方已上架包缺少 uses: ${meta.slug}`);
		for (const u of meta.uses) {
			assert.ok(taxonomy.uses[u], `未知 uses "${u}": ${meta.slug}`);
		}
		if (meta.looks) {
			assert.ok(Array.isArray(meta.looks), `looks 必须为数组: ${meta.slug}`);
			for (const l of meta.looks) {
				assert.ok(taxonomy.looks[l], `未知 looks "${l}": ${meta.slug}`);
			}
		}

		const pubDir = path.join(ROOT, 'published', meta.slug);
		assert.ok(fs.existsSync(path.join(pubDir, 'inspect.json')), `缺少 inspect.json: ${meta.slug}`);
		const archive = path.join(pubDir, `${meta.slug}.mkfx`);
		assert.ok(fs.existsSync(archive), `缺少 .mkfx 归档: ${meta.slug}`);
		const manifest = path.join(packagesDir, entry.name, 'package', 'manifest.json');
		const inspect = readJson(path.join(pubDir, 'inspect.json'));
		archiveRequirements(manifest, archive, inspect);
		publishedSlugs.add(meta.slug);
	}

	assert.ok(Array.isArray(collections), 'collections.json 必须为数组');
	const seenColIds = new Set();
	for (const col of collections) {
		assert.match(col.id, SLUG_RE, `无效选集 id: ${col.id}`);
		assert.ok(!seenColIds.has(col.id), `重复选集 id: ${col.id}`);
		seenColIds.add(col.id);
		assert.ok(col.title?.trim(), `选集缺少 title: ${col.id}`);
		assert.ok(col.summary?.trim(), `选集缺少 summary: ${col.id}`);
		assert.ok(Array.isArray(col.slugs) && col.slugs.length > 0, `空选集: ${col.id}`);
		const seenMembers = new Set();
		for (const slug of col.slugs) {
			assert.ok(!seenMembers.has(slug), `选集 ${col.id} 含重复成员: ${slug}`);
			seenMembers.add(slug);
			assert.ok(!unverifiedSlugs.has(slug), `选集 ${col.id} 引用未验收包: ${slug}`);
			assert.ok(publishedSlugs.has(slug), `选集 ${col.id} 引用未知/未上架包: ${slug}`);
		}
	}

	console.log(
		`[verify-market] 源数据通过：${publishedSlugs.size} 包，uses=${Object.keys(taxonomy.uses).length}，looks=${Object.keys(taxonomy.looks).length}，collections=${collections.length}`,
	);
	return { taxonomy, collections, marketBySlug, publishedSlugs };
}

function verifyDistCatalogAndQueries({ taxonomy, collections, publishedSlugs }) {
	const distDir = path.join(ROOT, 'dist');
	const catalogPath = path.join(distDir, 'api', 'v1', 'catalog.json');
	assert.ok(fs.existsSync(catalogPath), `缺少构建产物 ${catalogPath}，请先运行 pnpm run build`);

	const catalog = readJson(catalogPath);
	assert.equal(catalog.schemaVersion, 1, 'catalog.schemaVersion 必须为 1');
	assert.equal(catalog.totalCount, catalog.packages.length, 'totalCount 必须等于 packages.length');
	assert.equal(catalog.packages.length, publishedSlugs.size, 'dist 包数量与已上架源数据不一致');
	assert.deepEqual(catalog.taxonomy, taxonomy, 'dist catalog.taxonomy 与 data/taxonomy.json 不一致');
	assert.deepEqual(catalog.collections, collections, 'dist catalog.collections 与 data/collections.json 不一致');

	for (const summary of catalog.packages) {
		assert.ok(Array.isArray(summary.uses) && summary.uses.length > 0, `catalog 摘要缺少 uses: ${summary.slug}`);
		assert.ok(Array.isArray(summary.looks), `catalog 摘要缺少 looks: ${summary.slug}`);
		assert.equal(typeof summary.transparentSafe, 'boolean', `catalog 摘要缺少布尔 transparentSafe: ${summary.slug}`);

		const detailApiPath = path.join(distDir, 'api', 'v1', 'packages', `${summary.slug}.json`);
		assert.ok(fs.existsSync(detailApiPath), `缺少单包详情 API: ${detailApiPath}`);
		const detail = readJson(detailApiPath);
		assert.equal(detail.schemaVersion, 1);
		assert.deepEqual(detail.uses, summary.uses, `摘要与详情 uses 不一致: ${summary.slug}`);
		assert.deepEqual(detail.looks, summary.looks, `摘要与详情 looks 不一致: ${summary.slug}`);
		assert.deepEqual(detail.archive, summary.archive, `摘要与详情 archive 不一致: ${summary.slug}`);
		const inspect = readJson(path.join(ROOT, 'published', summary.slug, 'inspect.json'));
		assert.equal(summary.archive.sha256, inspect.archiveSha256, `摘要的归档与 inspect 不一致: ${summary.slug}`);
		assert.deepEqual(summary.requires, inspect.requires, `摘要与 inspect 的 requires 不一致: ${summary.slug}`);
		assert.deepEqual(detail.requires, summary.requires, `详情与摘要的 requires 不一致: ${summary.slug}`);
		assert.deepEqual(detail.media, summary.media, `摘要与详情 media 不一致: ${summary.slug}`);

		const detailPagePath = path.join(distDir, 'effects', summary.slug, 'index.html');
		assert.ok(fs.existsSync(detailPagePath), `缺少详情页 HTML: ${detailPagePath}`);
		const html = fs.readFileSync(detailPagePath, 'utf8');
		const hint = sdkApiHint(summary.requires);
		assert.equal(html.includes('data-sdk-api'), Boolean(hint), `详情页 API 提示不匹配: ${summary.slug}`);
		if (hint) assert.ok(html.includes(hint), `详情页缺少 API 要求: ${summary.slug}`);
	}

	// 运行共同查询回归样本
	const fixture = readJson(path.join(ROOT, 'tests', 'fixtures', 'query-cases.json'));
	const queryPackages = catalog.packages.map((p) => ({
		slug: p.slug,
		packageId: p.packageId,
		name: p.name,
		subtitle: p.subtitle,
		summary: p.summary,
		category: p.category,
		tags: p.tags,
		uses: p.uses ?? [],
		looks: p.looks ?? [],
		authorName: p.author.name,
		transparentSafe: p.transparentSafe,
		requires: p.requires,
		exportKinds: p.exportKinds,
		recommendedFor: p.recommendedFor ?? [],
		hasTransparentPreview: Boolean(p.media.transparentPreviewVideoUrl),
		hasPreviewVideo: Boolean(p.media.previewVideoUrl),
	}));

	const index = buildQueryIndex(queryPackages, catalog.taxonomy);
	for (const tc of fixture.cases) {
		const res = runMarketQuery(index, { query: tc.query, filters: tc.filters });
		const gotSlugs = res.items.map((item) => item.pkg.slug);
		assert.equal(
			gotSlugs.length,
			tc.expectedCount,
			`用例 [${tc.id}] 命中数不符：期望 ${tc.expectedCount}，实际 ${gotSlugs.length} (${gotSlugs.join(', ')})`,
		);
		if (tc.expectedSlugs) {
			assert.deepEqual(gotSlugs, tc.expectedSlugs, `用例 [${tc.id}] slug 序列不符`);
		}
		if (tc.expectedSlugsUnordered) {
			assert.deepEqual(
				[...gotSlugs].sort(),
				[...tc.expectedSlugsUnordered].sort(),
				`用例 [${tc.id}] slug 集合不符`,
			);
		}
		if (tc.mustIncludeSlugs) {
			for (const slug of tc.mustIncludeSlugs) {
				assert.ok(gotSlugs.includes(slug), `用例 [${tc.id}] 缺少期望项 ${slug}`);
			}
		}
	}

	console.log(`[verify-market] 构建产物通过：${catalog.packages.length} 个详情 API 与页面，${fixture.cases.length} 条检索回归样本全部通过`);
}

verifySdkApiRequirements();
const sourceData = verifyTaxonomyAndCollections();
if (!process.argv.includes('--source-only')) {
	verifyDistCatalogAndQueries(sourceData);
}
