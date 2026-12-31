import type { MarketTaxonomy } from './types';

export type MarketSortMode = 'auto' | 'recommended' | 'name';

export type FilterGroupKey = 'uses' | 'looks' | 'format' | 'transparentSafe' | 'exp' | 'req';

export interface QueryablePackage {
	slug: string;
	packageId: string;
	name: string;
	subtitle?: string | null;
	summary: string;
	category: string;
	tags: string[];
	uses: string[];
	looks: string[];
	authorName: string;
	transparentSafe: boolean;
	requires: string[];
	exportKinds: string[];
	recommendedFor: string[];
	hasTransparentPreview: boolean;
	hasPreviewVideo: boolean;
}

export interface MarketFilterSelection {
	uses: string[];
	looks: string[];
	format: string[];
	transparentSafe: string[];
	exp: string[];
	req: string[];
}

export interface FacetOption {
	id: string;
	label: string;
	count: number;
	selected: boolean;
}

export interface IndexedPackage {
	pkg: QueryablePackage;
	order: number;
	/** 0: 标识与名称, 1: 规范词与别名, 2: 标签/作者/技术字段, 3: 简介与场景 */
	layers: string[][];
	facets: Record<FilterGroupKey, string[]>;
}

export interface MarketQueryIndex {
	taxonomy: MarketTaxonomy;
	items: IndexedPackage[];
	dictTerms: string[];
	explicitMap: Map<string, { group: 'uses' | 'looks'; id: string }>;
	facetLabels: Record<FilterGroupKey, Map<string, string>>;
	/** 各组全量取值集合（用于判断无区分度隐藏） */
	distinctValues: Record<FilterGroupKey, Set<string>>;
}

export interface MarketQueryInput {
	query?: string;
	sort?: MarketSortMode;
	filters?: Partial<MarketFilterSelection>;
	/** 限定候选 slug 集合（如收藏页签） */
	allowedPackageIds?: Set<string> | null;
}

export interface MarketQueryResult {
	/** 经过候选范围 + 搜索词过滤后的基础集合（用于分面计数） */
	base: IndexedPackage[];
	/** 经过所有条件过滤与排序后的最终结果 */
	items: IndexedPackage[];
	/** 按各组计算出的分面选项与独立包计数 */
	facets: Record<FilterGroupKey, FacetOption[]>;
	/** 当前实际生效的归一化筛选对象 */
	activeFilters: MarketFilterSelection;
}

const EXPORT_KIND_LABELS: Record<string, string> = {
	controller: '控制器',
	material: '材质',
	graph: '后处理图',
};

const REQUIRE_LABELS: Record<string, string> = {
	'sdk.api.2.10.r1': 'SDK 2.10 API r1',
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

const FORMAT_LABELS: Record<string, string> = {
	alpha: '有透明预览',
};

const TRANSPARENT_SAFE_LABELS: Record<string, string> = {
	yes: '支持透明导出',
	no: '仅不透明背景',
};

const CJK_TERM_RE = /^[\u4e00-\u9fff]{2,}$/;
const CJK_RUN_RE = /^[\u4e00-\u9fff]{4,}$/;

const EXTRA_DICT_TERMS = ['扫字', '起唱', '材质', '逐字', '轨迹', '强调', '玻璃', '淡入', '淡出'];

export function normalizeQueryText(value: string): string {
	return value.normalize('NFKC').toLowerCase().trim().replace(/\s+/g, ' ');
}

function normalizeList(values: (string | null | undefined)[]): string[] {
	const out: string[] = [];
	for (const raw of values) {
		if (!raw) continue;
		const norm = normalizeQueryText(raw);
		if (norm) out.push(norm);
	}
	return out;
}

export function createEmptyFilters(): MarketFilterSelection {
	return {
		uses: [],
		looks: [],
		format: [],
		transparentSafe: [],
		exp: [],
		req: [],
	};
}

export function sanitizeFilters(raw?: Partial<MarketFilterSelection>): MarketFilterSelection {
	const empty = createEmptyFilters();
	if (!raw) return empty;
	for (const key of Object.keys(empty) as FilterGroupKey[]) {
		const arr = raw[key];
		if (Array.isArray(arr)) {
			empty[key] = Array.from(new Set(arr.filter((v): v is string => typeof v === 'string' && v.length > 0)));
		}
	}
	return empty;
}

export function formatExportKindLabel(kind: string): string {
	return EXPORT_KIND_LABELS[kind] ?? kind;
}

export function formatRequireFacetLabel(req: string): string {
	return Object.hasOwn(REQUIRE_LABELS, req) ? REQUIRE_LABELS[req] : req;
}

export function sdkApiHint(requires: readonly string[]): string | undefined {
	const apis = requires.filter((id) => id.startsWith('sdk.api.')).map(formatRequireFacetLabel);
	return apis.length ? `安装前请确认 App 支持 ${apis.join('、')}。` : undefined;
}

export function getTermLabel(taxonomy: MarketTaxonomy, group: 'uses' | 'looks', id: string): string {
	return taxonomy[group]?.[id]?.label ?? id;
}

export function buildQueryIndex(
	packages: QueryablePackage[],
	taxonomy: MarketTaxonomy,
): MarketQueryIndex {
	const dictSet = new Set<string>(EXTRA_DICT_TERMS);
	const explicitMap = new Map<string, { group: 'uses' | 'looks'; id: string }>();

	for (const group of ['uses', 'looks'] as const) {
		const map = taxonomy[group] ?? {};
		for (const [id, term] of Object.entries(map)) {
			for (const word of [term.label, ...term.aliases]) {
				const norm = normalizeQueryText(word);
				if (CJK_TERM_RE.test(norm)) {
					dictSet.add(norm);
					if (!explicitMap.has(norm)) {
						explicitMap.set(norm, { group, id });
					}
				}
			}
		}
	}
	// 高频简称映射到规范用途词（与原型规则一致）
	if (taxonomy.uses?.particle && !explicitMap.has('扫字')) {
		explicitMap.set('扫字', { group: 'uses', id: 'particle' });
	}
	if (taxonomy.uses?.material && !explicitMap.has('材质')) {
		explicitMap.set('材质', { group: 'uses', id: 'material' });
	}
	if (taxonomy.uses?.transform && !explicitMap.has('强调')) {
		explicitMap.set('强调', { group: 'uses', id: 'transform' });
	}

	const dictTerms = Array.from(dictSet).sort((a, b) => b.length - a.length);

	const facetLabels: Record<FilterGroupKey, Map<string, string>> = {
		uses: new Map(Object.entries(taxonomy.uses ?? {}).map(([id, t]) => [id, t.label])),
		looks: new Map(Object.entries(taxonomy.looks ?? {}).map(([id, t]) => [id, t.label])),
		format: new Map(Object.entries(FORMAT_LABELS)),
		transparentSafe: new Map(Object.entries(TRANSPARENT_SAFE_LABELS)),
		exp: new Map(Object.entries(EXPORT_KIND_LABELS)),
		req: new Map(Object.entries(REQUIRE_LABELS)),
	};

	const distinctValues: Record<FilterGroupKey, Set<string>> = {
		uses: new Set(),
		looks: new Set(),
		format: new Set(),
		transparentSafe: new Set(),
		exp: new Set(),
		req: new Set(),
	};

	const items: IndexedPackage[] = packages.map((pkg, order) => {
		const uses = pkg.uses.filter((id) => Boolean(taxonomy.uses?.[id]));
		const looks = pkg.looks.filter((id) => Boolean(taxonomy.looks?.[id]));
		const format = pkg.hasTransparentPreview ? ['alpha'] : [];
		const transparentSafe = [pkg.transparentSafe ? 'yes' : 'no'];
		const exp = Array.from(new Set(pkg.exportKinds));
		const req = Array.from(new Set(pkg.requires));

		const facets: Record<FilterGroupKey, string[]> = {
			uses,
			looks,
			format,
			transparentSafe,
			exp,
			req,
		};

		for (const key of Object.keys(facets) as FilterGroupKey[]) {
			for (const val of facets[key]) {
				distinctValues[key].add(val);
				if (key === 'exp' && !facetLabels.exp.has(val)) {
					facetLabels.exp.set(val, formatExportKindLabel(val));
				}
				if (key === 'req' && !facetLabels.req.has(val)) {
					facetLabels.req.set(val, formatRequireFacetLabel(val));
				}
			}
		}

		const termTokens: string[] = [];
		for (const id of uses) {
			const term = taxonomy.uses[id];
			if (term) termTokens.push(term.label, ...term.aliases);
		}
		for (const id of looks) {
			const term = taxonomy.looks[id];
			if (term) termTokens.push(term.label, ...term.aliases);
		}

		const layers: string[][] = [
			normalizeList([pkg.name, pkg.subtitle, pkg.packageId, pkg.slug]),
			normalizeList(termTokens),
			normalizeList([
				...pkg.tags,
				pkg.authorName,
				pkg.category,
				...exp,
				...exp.map(formatExportKindLabel),
				...req,
				...req.map(formatRequireFacetLabel),
				pkg.hasTransparentPreview ? FORMAT_LABELS.alpha : '',
				pkg.transparentSafe ? '透明安全' : '',
			]),
			normalizeList([pkg.summary, ...pkg.recommendedFor]),
		];

		return { pkg, order, layers, facets };
	});

	return {
		taxonomy,
		items,
		dictTerms,
		explicitMap,
		facetLabels,
		distinctValues,
	};
}

export function segmentChineseWord(word: string, dictTerms: string[]): string[] {
	if (!CJK_RUN_RE.test(word) || word.length > 24 || dictTerms.includes(word)) {
		return [word];
	}
	const dp = new Map<number, string[]>([[word.length, []]]);
	for (let i = word.length - 2; i >= 0; i--) {
		for (const term of dictTerms) {
			if (word.startsWith(term, i) && dp.has(i + term.length)) {
				dp.set(i, [term, ...dp.get(i + term.length)!]);
				break;
			}
		}
	}
	return dp.get(0) ?? [word];
}

export function scoreIndexedPackage(
	item: IndexedPackage,
	rawQuery: string,
	index: MarketQueryIndex,
): number {
	const query = normalizeQueryText(rawQuery);
	if (!query) return 0;

	// 完整包 ID、slug、中英文名称精确匹配优先
	if (item.layers[0].includes(query)) return 1000;

	const tokens = query.split(' ').flatMap((part) => segmentChineseWord(part, index.dictTerms));
	const weights = [24, 16, 9, 3];
	let total = 0;

	for (const token of tokens) {
		const explicit = index.explicitMap.get(token);
		if (explicit) {
			const hasTerm = item.facets[explicit.group].includes(explicit.id);
			const inPrimary = item.layers[0].some((field) => field.includes(token));
			if (!hasTerm && !inPrimary) return -1;
		}
		const layerIdx = item.layers.findIndex((fields) => fields.some((f) => f.includes(token)));
		if (layerIdx < 0) return -1;
		total += weights[layerIdx] + (item.layers[layerIdx].includes(token) ? 5 : 0);
	}

	return total;
}

function matchesFilters(
	item: IndexedPackage,
	filters: MarketFilterSelection,
	exceptGroup?: FilterGroupKey,
): boolean {
	for (const key of Object.keys(filters) as FilterGroupKey[]) {
		if (key === exceptGroup) continue;
		const selected = filters[key];
		if (selected.length === 0) continue;
		if (!item.facets[key].some((v) => selected.includes(v))) return false;
	}
	return true;
}

export function runMarketQuery(
	index: MarketQueryIndex,
	input: MarketQueryInput = {},
): MarketQueryResult {
	const query = normalizeQueryText(input.query ?? '');
	const sort: MarketSortMode = input.sort ?? 'auto';
	const activeFilters = sanitizeFilters(input.filters);
	const allowedIds = input.allowedPackageIds ?? null;

	const scored: Array<{ item: IndexedPackage; score: number }> = [];
	for (const item of index.items) {
		if (allowedIds && !allowedIds.has(item.pkg.packageId)) continue;
		const score = scoreIndexedPackage(item, query, index);
		if (score >= 0) scored.push({ item, score });
	}

	const base = scored.map((entry) => entry.item);
	const filtered = scored.filter(({ item }) => matchesFilters(item, activeFilters));

	filtered.sort((a, b) => {
		if (sort === 'name') {
			return a.item.pkg.name.localeCompare(b.item.pkg.name, 'zh-Hans-CN');
		}
		if (sort === 'auto' && query) {
			if (b.score !== a.score) return b.score - a.score;
		}
		return a.item.order - b.item.order;
	});

	const facetKeys: FilterGroupKey[] = ['uses', 'looks', 'format', 'transparentSafe', 'exp', 'req'];
	const facets = {} as Record<FilterGroupKey, FacetOption[]>;

	for (const key of facetKeys) {
		const candidateSet = base.filter((item) => matchesFilters(item, activeFilters, key));
		const selectedSet = new Set(activeFilters[key]);

		// 获取该组所有可能的候选值，保持词表顺序或标签序
		const knownIds = Array.from(index.facetLabels[key].keys());
		const options: FacetOption[] = [];

		for (const id of knownIds) {
			const count = candidateSet.filter((item) => item.facets[key].includes(id)).length;
			const selected = selectedSet.has(id);
			// 无区分度的项（如全部都相同且未被选中）不展示在筛选项中，避免干扰
			const allSameAndUnused =
				key === 'transparentSafe' &&
				index.distinctValues.transparentSafe.size <= 1 &&
				!selected;
			if (allSameAndUnused) continue;
			if (key === 'req' && index.distinctValues.req.size === 0 && !selected) continue;
			if (count === 0 && !selected) continue;

			options.push({
				id,
				label: index.facetLabels[key].get(id) ?? id,
				count,
				selected,
			});
		}

		// 若存在已选中但不在已知词表中的 ID（兼容旧源），保留以支持撤销
		for (const id of selectedSet) {
			if (!options.some((o) => o.id === id)) {
				options.push({
					id,
					label: index.facetLabels[key].get(id) ?? id,
					count: candidateSet.filter((item) => item.facets[key].includes(id)).length,
					selected: true,
				});
			}
		}

		facets[key] = options;
	}

	return {
		base,
		items: filtered.map((entry) => entry.item),
		facets,
		activeFilters,
	};
}

/**
 * 相似效果推荐：排除自身，优先同用途数量，再按共同视觉特征数排序，同分保留原序。
 */
export function getSimilarPackages<T extends { slug: string; uses: string[]; looks: string[] }>(
	target: T,
	all: T[],
	limit = 3,
): T[] {
	const useSet = new Set(target.uses);
	const lookSet = new Set(target.looks);

	return all
		.map((pkg, order) => {
			if (pkg.slug === target.slug) return null;
			const sharedUses = pkg.uses.filter((id) => useSet.has(id)).length;
			const sharedLooks = pkg.looks.filter((id) => lookSet.has(id)).length;
			if (sharedUses === 0 && sharedLooks === 0) return null;
			return { pkg, sharedUses, sharedLooks, order };
		})
		.filter((entry): entry is NonNullable<typeof entry> => entry !== null)
		.sort(
			(a, b) =>
				b.sharedUses - a.sharedUses ||
				b.sharedLooks - a.sharedLooks ||
				a.order - b.order,
		)
		.slice(0, limit)
		.map((entry) => entry.pkg);
}

/** 用于 URL query 的轻量序列化/反序列化（保证分享、前进/后退恢复同一结果集） */
export const QUERY_FILTER_KEYS: readonly FilterGroupKey[] = [
	'uses',
	'looks',
	'format',
	'transparentSafe',
	'exp',
	'req',
];

export function hasActiveFilters(filters: MarketFilterSelection): boolean {
	return QUERY_FILTER_KEYS.some((key) => filters[key].length > 0);
}
