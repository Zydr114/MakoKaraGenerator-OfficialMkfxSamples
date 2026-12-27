import fs from 'node:fs';
import path from 'node:path';
import { toAbsoluteUrl } from './paths';
import { buildAppInstallUri } from './protocol';
import type {
	CatalogPackageSummary,
	LoadedMarketPackage,
	MarketCatalogV1,
	MarketCategoryId,
	MarketCategoryMeta,
	MarketCollection,
	MarketPackageDetailV1,
	MarketTaxonomy,
	MkfxInspectPayload,
	PackageMarketMeta,
} from './types';

export const REPOSITORY_URL = 'https://github.com/Zydr114/MakoKaraGenerator-OfficialMkfxSamples';
export const APP_REPOSITORY_URL = 'https://github.com/Zydr114/MakoKaraGenerator-App';
export const DEVKIT_REPOSITORY_URL = 'https://github.com/Zydr114/MakoKaraGenerator-MkfxDevKit';
export const DOCS_SITE_URL = 'https://mako.talium.site';

export const MARKET_INFO = {
	marketId: 'makokara.official',
	name: 'MakoKara 官方 MKFX 效果市场',
	shortName: 'MKFX Market',
	description: 'MakoKaraGenerator 官方动态特效包市场：在线预览、参数查阅、一键下载与 App 市场源接入。',
	sdkCompatibility: {
		packageVersion: 3,
		minSdkVersion: '2.10.0',
	},
} as const;

export const MARKET_CATEGORIES: readonly MarketCategoryMeta[] = [
	{
		id: 'controller',
		label: '控制器特效',
		shortLabel: 'Controller',
		description: '基于 C# 纯求值控制器的逐字动画、入退场、节拍联动、粒子与矢量轨迹效果。',
	},
	{
		id: 'graph',
		label: '后处理图效果',
		shortLabel: 'ImageGraph',
		description: '基于节点图与 SkSL 着色器的辉光、色散、风蚀与风格化画面后处理。',
	},
	{
		id: 'material',
		label: '文字材质',
		shortLabel: 'Material',
		description: '可复用于未唱/已唱填充的折射玻璃、金属光泽等质感材质，内置透明导出兜底。',
	},
	{
		id: 'hybrid',
		label: '混合特效',
		shortLabel: 'Hybrid',
		description: '控制器与图效果/材质协同工作的高阶综合视效方案。',
	},
];

export const CATEGORY_MAP = new Map<MarketCategoryId, MarketCategoryMeta>(
	MARKET_CATEGORIES.map((c) => [c.id, c]),
);

const REQUIRES_LABELS: Record<string, string> = {
	'audio.features': '音频特征',
	'audio.rhythm': '音频节拍',
	'audio.spectrum': '音频频谱',
	'media.features': '画面特征',
	'backdrop.media': '底层背景采样',
	'backdrop.below': '下层合成采样',
	'line.exit': '行退场续播',
	'line.affine': '行级变换',
	'line.opacity': '行透明度',
	'token.affine': '词元变换',
	'token.opacity': '词元透明度',
	'token.warp': '词元网格变形',
	'cluster.affine': '字簇变换',
	'cluster.opacity': '字簇透明度',
	'cluster.warp': '字簇网格变形',
	'geometry.outline': '字形轮廓',
	'geometry.deformer': '弹性变形链',
	'geometry.history': '几何历史轨迹',
	'sweep.ink': '扫字墨迹探针',
	'style.fill': '填充调制',
	'style.stroke': '描边调制',
	'style.shadow': '阴影调制',
	'style.glow': '辉光调制',
	'style.glow.transient': '瞬态辉光',
	'style.wipe': '扫字调制',
	'material.localUV': '材质局部 UV',
	'material.glyphSdf': '字形距离场 SDF',
	'material.layer.transient': '临时材质层',
	'material.uniform': '材质动态参数',
	'image.graph': '后处理图',
	'image.graph.weight': '图效果权重',
	'graph.nodes.v2': '图节点 v2',
	'graph.params.dynamic': '图动态参数',
	'graph.space.local': '局部坐标采样',
	'graph.surface.float': '浮点 HDR 表面',
	'shader.stdlib.v1': '着色器标准库',
	'particles.continuous': '连续粒子发射',
	'particles.burst': '爆发粒子发射',
	'particles.sources.v2': '字形粒子源 v2',
	'particles.attachment': '粒子几何附着',
	'visuals.textSurface': '文字表面采样',
	'visuals.replacement': '文字本体接管',
	'visuals.mesh2d': '2D 网格绘制',
	'visuals.instances': '批量实例绘制',
	'visuals.layers.extended': '扩展渲染层级',
	'visuals.segments': '线段绘制',
	'visuals.dots': '点集绘制',
	'visuals.polyline': '折线绘制',
	'visuals.ribbon': '笔触缎带绘制',
	'visuals.paths': '矢量路径绘制',
	'visuals.sprites': '图集精灵绘制',
	'resources.svg.vector': 'SVG 矢量资源',
	'resources.svg.atlas': 'SVG 图集资源',
	'timeline.events.v2': '时间线事件 v2',
	'timeline.index': '时间线索引',
};

export function formatRequireLabel(req: string): string {
	return REQUIRES_LABELS[req] ?? req;
}

export function formatBytes(bytes: number): string {
	if (!Number.isFinite(bytes) || bytes < 0) return '0 B';
	if (bytes < 1024) return `${bytes} B`;
	if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
	return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function formatDurationUs(us: number): string {
	if (!Number.isFinite(us) || us <= 0) return '0 ms';
	if (us >= 1_000_000) {
		const sec = us / 1_000_000;
		return `${Number.isInteger(sec) ? sec : sec.toFixed(2)} s`;
	}
	return `${Math.round(us / 1000)} ms`;
}

const VALID_CATEGORIES = new Set<MarketCategoryId>(['controller', 'graph', 'material', 'hybrid']);
const SLUG_PATTERN = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const TERM_ID_PATTERN = /^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/;

function readJsonFile<T>(filePath: string): T {
	const raw = fs.readFileSync(filePath, 'utf-8');
	return JSON.parse(raw) as T;
}

function normalizeTermToken(value: string): string {
	return value.normalize('NFKC').toLowerCase().trim().replace(/\s+/g, ' ');
}

function validateTaxonomy(taxonomy: MarketTaxonomy, filePath: string): void {
	if (!taxonomy || typeof taxonomy !== 'object') {
		throw new Error(`[taxonomy] 词表必须为对象：${filePath}`);
	}
	const seenExplicitTerms = new Map<string, string>();
	for (const group of ['uses', 'looks'] as const) {
		const entries = taxonomy[group];
		if (!entries || typeof entries !== 'object' || Array.isArray(entries)) {
			throw new Error(`[taxonomy] 缺少分组 "${group}"：${filePath}`);
		}
		const keys = Object.keys(entries);
		if (keys.length === 0) {
			throw new Error(`[taxonomy] 分组 "${group}" 不能为空：${filePath}`);
		}
		for (const id of keys) {
			if (!TERM_ID_PATTERN.test(id)) {
				throw new Error(`[taxonomy] 无效词 ID "${group}.${id}"：${filePath}`);
			}
			const term = entries[id];
			if (!term || typeof term.label !== 'string' || !term.label.trim()) {
				throw new Error(`[taxonomy] 词 "${group}.${id}" 缺少有效 label：${filePath}`);
			}
			if (!Array.isArray(term.aliases)) {
				throw new Error(`[taxonomy] 词 "${group}.${id}" 的 aliases 必须为数组：${filePath}`);
			}
			const seenInTerm = new Set<string>();
			for (const rawWord of [term.label, ...term.aliases]) {
				if (typeof rawWord !== 'string' || !rawWord.trim()) {
					throw new Error(`[taxonomy] 词 "${group}.${id}" 存在空 label 或 alias：${filePath}`);
				}
				const norm = normalizeTermToken(rawWord);
				if (seenInTerm.has(norm)) {
					throw new Error(`[taxonomy] 词 "${group}.${id}" 内部存在重复别名 "${rawWord}"：${filePath}`);
				}
				seenInTerm.add(norm);
				const prev = seenExplicitTerms.get(norm);
				if (prev && prev !== `${group}.${id}`) {
					throw new Error(
						`[taxonomy] 词 "${rawWord}" 存在歧义：同时映射 "${prev}" 与 "${group}.${id}"（${filePath}）`,
					);
				}
				seenExplicitTerms.set(norm, `${group}.${id}`);
			}
		}
	}
}

function validateMarketMeta(meta: PackageMarketMeta, filePath: string, taxonomy: MarketTaxonomy): void {
	if (!meta.slug || !SLUG_PATTERN.test(meta.slug)) {
		throw new Error(`[market] 无效 slug "${meta.slug}"（仅允许小写 kebab-case）：${filePath}`);
	}
	if (!meta.packageId || typeof meta.packageId !== 'string') {
		throw new Error(`[market] 缺少 packageId：${filePath}`);
	}
	if (!meta.summary || typeof meta.summary !== 'string') {
		throw new Error(`[market] 缺少 summary：${filePath}`);
	}
	if (!VALID_CATEGORIES.has(meta.category)) {
		throw new Error(`[market] 不支持的 category "${meta.category}"：${filePath}`);
	}
	if (!Array.isArray(meta.tags)) {
		throw new Error(`[market] tags 必须为字符串数组：${filePath}`);
	}
	if (!meta.author?.name) {
		throw new Error(`[market] 缺少 author.name：${filePath}`);
	}
	if (meta.verified) {
		if (typeof meta.transparentSafe !== 'boolean') {
			throw new Error(`[market] 官方已上架包必须显式声明布尔值 transparentSafe：${filePath}`);
		}
		if (!Array.isArray(meta.uses) || meta.uses.length === 0) {
			throw new Error(`[market] 官方已上架包必须至少声明一个 uses：${filePath}`);
		}
	}
	if (meta.uses !== undefined) {
		if (!Array.isArray(meta.uses)) {
			throw new Error(`[market] uses 必须为字符串数组：${filePath}`);
		}
		const seen = new Set<string>();
		for (const id of meta.uses) {
			if (!taxonomy.uses[id]) {
				throw new Error(`[market] 未知 uses ID "${id}"：${filePath}`);
			}
			if (seen.has(id)) {
				throw new Error(`[market] 重复 uses ID "${id}"：${filePath}`);
			}
			seen.add(id);
		}
	}
	if (meta.looks !== undefined) {
		if (!Array.isArray(meta.looks)) {
			throw new Error(`[market] looks 必须为字符串数组：${filePath}`);
		}
		const seen = new Set<string>();
		for (const id of meta.looks) {
			if (!taxonomy.looks[id]) {
				throw new Error(`[market] 未知 looks ID "${id}"：${filePath}`);
			}
			if (seen.has(id)) {
				throw new Error(`[market] 重复 looks ID "${id}"：${filePath}`);
			}
			seen.add(id);
		}
	}
}

function validateCollections(
	collections: MarketCollection[],
	filePath: string,
	publishedSlugs: Set<string>,
	unverifiedSlugs: Set<string>,
): void {
	if (!Array.isArray(collections)) {
		throw new Error(`[collections] 选集必须为数组：${filePath}`);
	}
	const seenIds = new Set<string>();
	for (const col of collections) {
		if (!col || typeof col !== 'object') {
			throw new Error(`[collections] 选集项必须为对象：${filePath}`);
		}
		if (!col.id || !SLUG_PATTERN.test(col.id)) {
			throw new Error(`[collections] 无效选集 id "${col.id}"：${filePath}`);
		}
		if (seenIds.has(col.id)) {
			throw new Error(`[collections] 重复选集 id "${col.id}"：${filePath}`);
		}
		seenIds.add(col.id);
		if (!col.title?.trim()) {
			throw new Error(`[collections] 选集 "${col.id}" 缺少 title：${filePath}`);
		}
		if (!col.summary?.trim()) {
			throw new Error(`[collections] 选集 "${col.id}" 缺少 summary：${filePath}`);
		}
		if (!Array.isArray(col.slugs) || col.slugs.length === 0) {
			throw new Error(`[collections] 选集 "${col.id}" 不能为空：${filePath}`);
		}
		const seenSlugs = new Set<string>();
		for (const slug of col.slugs) {
			if (seenSlugs.has(slug)) {
				throw new Error(`[collections] 选集 "${col.id}" 包含重复成员 "${slug}"：${filePath}`);
			}
			seenSlugs.add(slug);
			if (unverifiedSlugs.has(slug)) {
				throw new Error(`[collections] 选集 "${col.id}" 引用了未验收包 "${slug}"：${filePath}`);
			}
			if (!publishedSlugs.has(slug)) {
				throw new Error(`[collections] 选集 "${col.id}" 引用了未知/未上架包 "${slug}"：${filePath}`);
			}
		}
	}
}

let cachedTaxonomy: MarketTaxonomy | null = null;
let cachedCollections: MarketCollection[] | null = null;
let cachedPackages: LoadedMarketPackage[] | null = null;
let cachedUnverifiedSlugs: Set<string> | null = null;

export function loadTaxonomy(): MarketTaxonomy {
	if (cachedTaxonomy) return cachedTaxonomy;
	const filePath = path.join(process.cwd(), 'data', 'taxonomy.json');
	const taxonomy = readJsonFile<MarketTaxonomy>(filePath);
	validateTaxonomy(taxonomy, filePath);
	cachedTaxonomy = taxonomy;
	return taxonomy;
}

export function loadCollections(): MarketCollection[] {
	if (cachedCollections) return cachedCollections;
	const packages = loadPublishedPackages();
	const publishedSlugs = new Set(packages.map((p) => p.slug));
	const unverifiedSlugs = cachedUnverifiedSlugs ?? new Set<string>();
	const filePath = path.join(process.cwd(), 'data', 'collections.json');
	if (!fs.existsSync(filePath)) {
		cachedCollections = [];
		return cachedCollections;
	}
	const collections = readJsonFile<MarketCollection[]>(filePath);
	validateCollections(collections, filePath, publishedSlugs, unverifiedSlugs);
	cachedCollections = collections;
	return collections;
}

/**
 * 扫描 packages/<Dir>/market.json 与 published/<slug>/inspect.json，
 * 聚合为经校验的单一数据源。仅加载 verified === true 且已完成发布打包的效果包。
 */
export function loadPublishedPackages(): LoadedMarketPackage[] {
	if (cachedPackages) return cachedPackages;

	const rootDir = process.cwd();
	const packagesDir = path.join(rootDir, 'packages');
	const publishedRoot = path.join(rootDir, 'published');
	const taxonomy = loadTaxonomy();
	const unverifiedSlugs = new Set<string>();

	if (!fs.existsSync(packagesDir)) {
		cachedPackages = [];
		cachedUnverifiedSlugs = unverifiedSlugs;
		return cachedPackages;
	}

	const entries = fs.readdirSync(packagesDir, { withFileTypes: true });
	const loaded: LoadedMarketPackage[] = [];
	const seenSlugs = new Set<string>();
	const seenPackageIds = new Set<string>();

	for (const entry of entries) {
		if (!entry.isDirectory()) continue;
		const dirName = entry.name;
		const marketPath = path.join(packagesDir, dirName, 'market.json');
		if (!fs.existsSync(marketPath)) continue;

		const meta = readJsonFile<PackageMarketMeta>(marketPath);
		validateMarketMeta(meta, marketPath, taxonomy);

		if (!meta.verified) {
			// 未经人工验收的效果包不进入公开市场
			unverifiedSlugs.add(meta.slug);
			continue;
		}

		if (seenSlugs.has(meta.slug)) {
			throw new Error(`[market] 检测到重复 slug "${meta.slug}"：${marketPath}`);
		}
		if (seenPackageIds.has(meta.packageId)) {
			throw new Error(`[market] 检测到重复 packageId "${meta.packageId}"：${marketPath}`);
		}

		const pubDir = path.join(publishedRoot, meta.slug);
		const inspectPath = path.join(pubDir, 'inspect.json');
		if (!fs.existsSync(inspectPath)) {
			throw new Error(
				`[market] 已标记 verified 的包 "${meta.slug}" 缺少发布元数据 ${inspectPath}，请先运行 pnpm run publish:pkg ${dirName}`,
			);
		}

		const inspect = readJsonFile<MkfxInspectPayload>(inspectPath);
		if (inspect.packageId !== meta.packageId) {
			throw new Error(
				`[market] packageId 不一致：market.json="${meta.packageId}" vs inspect.json="${inspect.packageId}"`,
			);
		}

		const archiveFileName = `${meta.slug}.mkfx`;
		const archivePath = path.join(pubDir, archiveFileName);
		if (!fs.existsSync(archivePath)) {
			throw new Error(`[market] 缺少已打包归档文件：${archivePath}`);
		}

		const archiveSizeBytes = inspect.archiveSizeBytes ?? fs.statSync(archivePath).size;
		const archiveSha256 = inspect.archiveSha256;
		if (!archiveSha256) {
			throw new Error(`[market] inspect.json 缺少 archiveSha256（请基于 .mkfx 归档执行 mkfx inspect）：${inspectPath}`);
		}

		const exportKinds = Array.from(new Set((inspect.exports ?? []).map((e) => e.kind)));
		seenSlugs.add(meta.slug);
		seenPackageIds.add(meta.packageId);

		loaded.push({
			dirName,
			slug: meta.slug,
			packageId: inspect.packageId,
			name: meta.title?.trim() || inspect.name,
			subtitle: meta.subtitle?.trim() || null,
			summary: meta.summary.trim(),
			description: meta.description?.trim() || null,
			previewNotes: meta.previewNotes?.trim() || null,
			version: inspect.version,
			revision: inspect.revision,
			packageVersion: inspect.packageVersion,
			sdkVersion: inspect.sdkVersion,
			shaderProfile: inspect.shaderProfile,
			category: meta.category,
			tags: meta.tags.map((t) => t.trim()).filter(Boolean),
			uses: [...(meta.uses ?? [])],
			looks: [...(meta.looks ?? [])],
			author: meta.author,
			license: meta.license?.trim() || 'MIT',
			featured: Boolean(meta.featured),
			featuredOrder: typeof meta.featuredOrder === 'number' ? meta.featuredOrder : 999,
			verified: true,
			verifiedAt: meta.verifiedAt ?? null,
			transparentSafe: meta.transparentSafe ?? true,
			recommendedFor: meta.recommendedFor ?? [],
			requires: inspect.requires ?? [],
			exportKinds,
			lineExitDurationUs: inspect.lineExitDurationUs ?? 0,
			emitters: inspect.emitters ?? [],
			exports: inspect.exports ?? [],
			parameters: inspect.parameters ?? [],
			files: inspect.files ?? [],
			readmeMarkdown: inspect.readme ?? null,
			archiveFileName,
			archiveSizeBytes,
			archiveSha256,
			hasCover: fs.existsSync(path.join(pubDir, 'cover.webp')),
			hasPreviewVideo: fs.existsSync(path.join(pubDir, 'preview.webm')),
			hasTransparentPreviewVideo: fs.existsSync(path.join(pubDir, 'preview-transparent.webm')),
			sourceUrl: `${REPOSITORY_URL}/tree/main/packages/${dirName}`,
		});
	}

	loaded.sort((a, b) => {
		if (a.featured !== b.featured) return a.featured ? -1 : 1;
		if (a.featuredOrder !== b.featuredOrder) return a.featuredOrder - b.featuredOrder;
		return a.name.localeCompare(b.name, 'zh-Hans-CN');
	});

	cachedPackages = loaded;
	cachedUnverifiedSlugs = unverifiedSlugs;
	return loaded;
}

export function toCatalogSummary(pkg: LoadedMarketPackage, site?: URL): CatalogPackageSummary {
	const catalogUrl = toAbsoluteUrl('api/v1/catalog.json', site);
	return {
		slug: pkg.slug,
		packageId: pkg.packageId,
		name: pkg.name,
		subtitle: pkg.subtitle,
		summary: pkg.summary,
		version: pkg.version,
		revision: pkg.revision,
		packageVersion: pkg.packageVersion,
		sdkVersion: pkg.sdkVersion,
		shaderProfile: pkg.shaderProfile,
		category: pkg.category,
		tags: pkg.tags,
		uses: pkg.uses,
		looks: pkg.looks,
		author: pkg.author,
		license: pkg.license,
		featured: pkg.featured,
		featuredOrder: pkg.featuredOrder,
		verified: pkg.verified,
		verifiedAt: pkg.verifiedAt,
		transparentSafe: pkg.transparentSafe,
		requires: pkg.requires,
		exportKinds: pkg.exportKinds,
		parameterCount: pkg.parameters.length,
		lineExitDurationUs: pkg.lineExitDurationUs,
		recommendedFor: pkg.recommendedFor,
		media: {
			coverUrl: pkg.hasCover ? toAbsoluteUrl(`files/${pkg.slug}/cover.webp`, site) : null,
			previewVideoUrl: pkg.hasPreviewVideo ? toAbsoluteUrl(`files/${pkg.slug}/preview.webm`, site) : null,
			transparentPreviewVideoUrl: pkg.hasTransparentPreviewVideo
				? toAbsoluteUrl(`files/${pkg.slug}/preview-transparent.webm`, site)
				: null,
		},
		archive: {
			fileName: pkg.archiveFileName,
			url: toAbsoluteUrl(`files/${pkg.slug}/${pkg.archiveFileName}`, site),
			sizeBytes: pkg.archiveSizeBytes,
			sha256: pkg.archiveSha256,
		},
		links: {
			detailPageUrl: toAbsoluteUrl(`effects/${pkg.slug}/`, site),
			detailApiUrl: toAbsoluteUrl(`api/v1/packages/${pkg.slug}.json`, site),
			sourceUrl: pkg.sourceUrl,
			installUri: buildAppInstallUri({
				catalogUrl,
				packageId: pkg.packageId,
				slug: pkg.slug,
			}),
		},
	};
}

export function buildMarketCatalogV1(site?: URL): MarketCatalogV1 {
	const taxonomy = loadTaxonomy();
	const packages = loadPublishedPackages();
	const collections = loadCollections();
	return {
		schemaVersion: 1,
		marketId: MARKET_INFO.marketId,
		name: MARKET_INFO.name,
		description: MARKET_INFO.description,
		generatedAt: new Date().toISOString(),
		siteUrl: toAbsoluteUrl('', site),
		apiBaseUrl: toAbsoluteUrl('api/v1', site),
		repositoryUrl: REPOSITORY_URL,
		sdkCompatibility: { ...MARKET_INFO.sdkCompatibility },
		categories: [...MARKET_CATEGORIES],
		taxonomy,
		collections,
		totalCount: packages.length,
		packages: packages.map((pkg) => toCatalogSummary(pkg, site)),
	};
}

export function buildPackageDetailV1(pkg: LoadedMarketPackage, site?: URL): MarketPackageDetailV1 {
	const summary = toCatalogSummary(pkg, site);
	return {
		schemaVersion: 1,
		...summary,
		description: pkg.description,
		previewNotes: pkg.previewNotes,
		emitters: pkg.emitters,
		exports: pkg.exports,
		parameters: pkg.parameters,
		files: pkg.files,
		readmeMarkdown: pkg.readmeMarkdown,
	};
}
