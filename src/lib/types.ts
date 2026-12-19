export type MarketCategoryId = 'controller' | 'graph' | 'material' | 'hybrid';

export interface MarketCategoryMeta {
	id: MarketCategoryId;
	label: string;
	shortLabel: string;
	description: string;
}

export interface MarketAuthor {
	name: string;
	url?: string;
}

export interface MarketTaxonomyTerm {
	label: string;
	aliases: string[];
}

export interface MarketTaxonomy {
	uses: Record<string, MarketTaxonomyTerm>;
	looks: Record<string, MarketTaxonomyTerm>;
}

export interface MarketCollection {
	id: string;
	title: string;
	summary: string;
	slugs: string[];
}

/**
 * 位于 packages/<PackageDir>/market.json 的面向市场的补充元数据。
 * 技术元数据（packageId/version/sdkVersion/sha256/parameters/exports/requires）统一由
 * `mkfx inspect --json` 自动产出，避免手工重复维护。
 */
export interface PackageMarketMeta {
	/** 市场路由与 API 唯一标识（kebab-case，例如 "utopia-emphasis"） */
	slug: string;
	/** 必须与 manifest.json 中的 packageId 完全一致 */
	packageId: string;
	/** 面向用户展示的主标题（可选，缺省回退 manifest.name） */
	title?: string;
	/** 简短副标题 / 英文名（可选） */
	subtitle?: string;
	/** 一句话亮点介绍（展示在卡片与 App 列表页） */
	summary: string;
	/** 详细说明（可选，展示在详情页头部） */
	description?: string;
	/** 效果主分类 */
	category: MarketCategoryId;
	/** 检索标签（建议 2~6 个，例如 ["逐字强调", "音频驱动", "透明安全"]） */
	tags: string[];
	/** 创作用途受控词 ID 列表（首项为卡片主用途） */
	uses?: string[];
	/** 视觉特征受控词 ID 列表 */
	looks?: string[];
	/** 作者信息 */
	author: MarketAuthor;
	/** 开源协议标识（默认 MIT） */
	license?: string;
	/** 是否精选推荐 */
	featured?: boolean;
	/** 精选排序权重（数字越小越靠前） */
	featuredOrder?: number;
	/** 是否已通过人工渲染验证并准予上架（必须为 true 才会进入公开市场） */
	verified: boolean;
	/** 人工验收日期（YYYY-MM-DD） */
	verifiedAt?: string;
	/** 是否验证支持透明通道导出 */
	transparentSafe?: boolean;
	/** 适用场景建议（如 "流行主歌"、"摇滚副歌"、"抒情慢歌"） */
	recommendedFor?: string[];
	/** 演示配置说明（如背景、字体、演示亮点） */
	previewNotes?: string;
}

/** 对应 MkfxDevKit `mkfx inspect <archive.mkfx> --json` 的完整结构 */
export interface MkfxInspectExportOutput {
	id: string;
	kind: string;
	target: string;
	requires?: string[];
}

export interface MkfxInspectExport {
	id: string;
	kind: 'controller' | 'graph' | 'material' | 'unknown';
	name: string;
	entryType?: string;
	graph?: string;
	bindingKinds?: string[];
	regions?: string[];
	coverageMode?: string;
	parameters?: string[];
	outputs?: MkfxInspectExportOutput[];
}

export interface MkfxInspectParameterEnumValue {
	value: string;
	label: string;
}

export interface MkfxInspectParameter {
	id: string;
	label: string;
	type: string;
	default?: unknown;
	min?: number;
	max?: number;
	step?: number;
	unit?: string;
	values?: MkfxInspectParameterEnumValue[];
	description?: string;
}

export interface MkfxInspectEmitter {
	id: string;
	kind: string;
	maxLifetimeUs: number;
}

export interface MkfxInspectFile {
	path: string;
	role: string;
	sizeBytes: number;
	sha256: string;
}

export interface MkfxInspectPayload {
	sourceKind: 'archive' | 'directory';
	sourcePath?: string;
	packageVersion: number;
	packageId: string;
	name: string;
	version: string;
	sdkVersion: string;
	shaderProfile: string;
	revision: string;
	archiveSizeBytes: number | null;
	archiveSha256: string | null;
	lineExitDurationUs: number;
	requires: string[];
	emitters: MkfxInspectEmitter[];
	exports: MkfxInspectExport[];
	parameters: MkfxInspectParameter[];
	files: MkfxInspectFile[];
	readme: string | null;
}

/** /api/v1/catalog.json 中的单包摘要对象（供 App 市场列表页直接消费） */
export interface CatalogPackageSummary {
	slug: string;
	packageId: string;
	name: string;
	subtitle: string | null;
	summary: string;
	version: string;
	revision: string;
	packageVersion: number;
	sdkVersion: string;
	shaderProfile: string;
	category: MarketCategoryId;
	tags: string[];
	uses?: string[];
	looks?: string[];
	author: MarketAuthor;
	license: string;
	featured: boolean;
	featuredOrder: number;
	verified: boolean;
	verifiedAt: string | null;
	transparentSafe: boolean;
	requires: string[];
	exportKinds: string[];
	parameterCount: number;
	lineExitDurationUs: number;
	recommendedFor: string[];
	media: {
		coverUrl: string | null;
		previewVideoUrl: string | null;
		transparentPreviewVideoUrl: string | null;
	};
	archive: {
		fileName: string;
		url: string;
		sizeBytes: number;
		sha256: string;
	};
	links: {
		detailPageUrl: string;
		detailApiUrl: string;
		sourceUrl: string;
		installUri: string;
	};
}

/** /api/v1/catalog.json 顶层响应结构 */
export interface MarketCatalogV1 {
	schemaVersion: 1;
	marketId: string;
	name: string;
	description: string;
	generatedAt: string;
	siteUrl: string;
	apiBaseUrl: string;
	repositoryUrl: string;
	sdkCompatibility: {
		packageVersion: number;
		minSdkVersion: string;
	};
	categories: MarketCategoryMeta[];
	taxonomy?: MarketTaxonomy;
	collections?: MarketCollection[];
	totalCount: number;
	packages: CatalogPackageSummary[];
}

/** /api/v1/packages/<slug>.json 完整单包详情响应结构 */
export interface MarketPackageDetailV1 extends CatalogPackageSummary {
	schemaVersion: 1;
	description: string | null;
	previewNotes: string | null;
	emitters: MkfxInspectEmitter[];
	exports: MkfxInspectExport[];
	parameters: MkfxInspectParameter[];
	files: MkfxInspectFile[];
	readmeMarkdown: string | null;
}

/** 站内页面渲染使用的统一模型（同时提供相对路径与绝对 URL） */
export interface LoadedMarketPackage {
	dirName: string;
	slug: string;
	packageId: string;
	name: string;
	subtitle: string | null;
	summary: string;
	description: string | null;
	previewNotes: string | null;
	version: string;
	revision: string;
	packageVersion: number;
	sdkVersion: string;
	shaderProfile: string;
	category: MarketCategoryId;
	tags: string[];
	uses: string[];
	looks: string[];
	author: MarketAuthor;
	license: string;
	featured: boolean;
	featuredOrder: number;
	verified: boolean;
	verifiedAt: string | null;
	transparentSafe: boolean;
	recommendedFor: string[];
	requires: string[];
	exportKinds: string[];
	lineExitDurationUs: number;
	emitters: MkfxInspectEmitter[];
	exports: MkfxInspectExport[];
	parameters: MkfxInspectParameter[];
	files: MkfxInspectFile[];
	readmeMarkdown: string | null;
	archiveFileName: string;
	archiveSizeBytes: number;
	archiveSha256: string;
	hasCover: boolean;
	hasPreviewVideo: boolean;
	hasTransparentPreviewVideo: boolean;
	sourceUrl: string;
}
