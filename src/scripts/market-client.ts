import {
	loadSavedPackageIds,
	normalizeCatalogKey,
	savePackageIds,
	toggleSavedPackageId,
} from '../lib/favorites';
import {
	QUERY_FILTER_KEYS,
	buildQueryIndex,
	createEmptyFilters,
	hasActiveFilters,
	normalizeQueryText,
	runMarketQuery,
	type FacetOption,
	type FilterGroupKey,
	type MarketFilterSelection,
	type MarketQueryResult,
	type MarketSortMode,
	type QueryablePackage,
} from '../lib/query';
import type { MarketCollection, MarketTaxonomy } from '../lib/types';

type MarketTab = 'home' | 'all' | 'saved';

interface MarketClientCollection extends MarketCollection {
	members: Array<{
		slug: string;
		name: string;
		displayTitle: string;
		primaryUseLabel: string;
		coverUrl: string | null;
		previewUrl: string | null;
		detailUrl: string;
	}>;
}

interface MarketClientBootstrap {
	catalogUrl: string;
	homeUrl: string;
	taxonomy: MarketTaxonomy;
	collections: MarketClientCollection[];
	packages: QueryablePackage[];
}

interface SavedViewMemory {
	scrollY: number;
	focusSlug: string | null;
	urlSearch: string;
	collectionIndex: number;
	memberIndex: number;
}

const VIEW_MEMORY_KEY = 'mkfx-market-view-memory-v1';
const LOOKS_COLLAPSED_LIMIT = 9;
const MOBILE_DRAWER_BREAKPOINT = 900;

function readBootstrap(): MarketClientBootstrap | null {
	const el = document.getElementById('market-bootstrap-data');
	if (!el?.textContent) return null;
	try {
		return JSON.parse(el.textContent) as MarketClientBootstrap;
	} catch {
		return null;
	}
}

function prefersReducedMotion(): boolean {
	return window.matchMedia('(prefers-reduced-motion: reduce)').matches;
}

function isNarrowScreen(): boolean {
	return window.innerWidth <= MOBILE_DRAWER_BREAKPOINT;
}

function readFiltersFromParams(params: URLSearchParams): MarketFilterSelection {
	const filters = createEmptyFilters();
	const mapping: Array<[string, FilterGroupKey]> = [
		['uses', 'uses'],
		['looks', 'looks'],
		['format', 'format'],
		['safe', 'transparentSafe'],
		['exp', 'exp'],
		['req', 'req'],
	];
	for (const [paramName, key] of mapping) {
		const raw = params.get(paramName);
		if (!raw) continue;
		filters[key] = Array.from(new Set(raw.split(',').map((v) => v.trim()).filter(Boolean)));
	}
	return filters;
}

function writeStateToUrl(
	state: { tab: MarketTab; query: string; sort: MarketSortMode; filters: MarketFilterSelection },
	replace = false,
): void {
	const url = new URL(window.location.href);
	const params = new URLSearchParams();

	if (state.tab !== 'home') params.set('tab', state.tab);
	const trimmedQuery = state.query.trim();
	if (trimmedQuery) params.set('q', trimmedQuery);
	if (state.sort !== 'auto') params.set('sort', state.sort);

	const mapping: Array<[string, FilterGroupKey]> = [
		['uses', 'uses'],
		['looks', 'looks'],
		['format', 'format'],
		['safe', 'transparentSafe'],
		['exp', 'exp'],
		['req', 'req'],
	];
	for (const [paramName, key] of mapping) {
		if (state.filters[key].length > 0) {
			params.set(paramName, state.filters[key].join(','));
		}
	}

	const nextSearch = params.toString();
	const nextUrl = `${url.pathname}${nextSearch ? `?${nextSearch}` : ''}${url.hash}`;
	const currentUrl = `${url.pathname}${url.search}${url.hash}`;
	if (nextUrl === currentUrl) return;

	if (replace) {
		window.history.replaceState(null, '', nextUrl);
	} else {
		window.history.pushState(null, '', nextUrl);
	}
}

function readStateFromUrl(): {
	tab: MarketTab;
	query: string;
	sort: MarketSortMode;
	filters: MarketFilterSelection;
} {
	const params = new URLSearchParams(window.location.search);
	const rawTab = params.get('tab');
	const query = params.get('q') ?? '';
	const rawSort = params.get('sort');
	const filters = readFiltersFromParams(params);

	let tab: MarketTab = rawTab === 'all' || rawTab === 'saved' ? rawTab : 'home';
	if (tab === 'home' && (query.trim() || hasActiveFilters(filters))) {
		tab = 'all';
	}
	const sort: MarketSortMode =
		rawSort === 'recommended' || rawSort === 'name' || rawSort === 'auto' ? rawSort : 'auto';
	return { tab, query, sort, filters };
}

function cloneFilters(filters: MarketFilterSelection): MarketFilterSelection {
	return {
		uses: [...filters.uses],
		looks: [...filters.looks],
		format: [...filters.format],
		transparentSafe: [...filters.transparentSafe],
		exp: [...filters.exp],
		req: [...filters.req],
	};
}

function createIconSvg(name: 'close' | 'bookmark' | 'bookmark_filled' | 'play' | 'pause' | 'delete', size = 16): SVGSVGElement {
	const paths: Record<typeof name, string> = {
		close:
			'M19 6.41 17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z',
		bookmark: 'M17 3H7c-1.1 0-2 .9-2 2v16l7-3 7 3V5c0-1.1-.9-2-2-2zm0 15-5-2.18L7 18V5h10v13z',
		bookmark_filled: 'M17 3H7c-1.1 0-2 .9-2 2v16l7-3 7 3V5c0-1.1-.9-2-2-2z',
		play: 'M8 5v14l11-7z',
		pause: 'M6 19h4V5H6v14zm8-14v14h4V5h-4z',
		delete: 'M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z',
	};
	const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
	svg.setAttribute('width', String(size));
	svg.setAttribute('height', String(size));
	svg.setAttribute('viewBox', '0 0 24 24');
	svg.setAttribute('fill', 'currentColor');
	svg.setAttribute('aria-hidden', 'true');
	const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
	path.setAttribute('d', paths[name]);
	svg.appendChild(path);
	return svg;
}

function saveViewMemory(memory: SavedViewMemory): void {
	try {
		sessionStorage.setItem(VIEW_MEMORY_KEY, JSON.stringify(memory));
	} catch {
		// ignore
	}
}

function consumeViewMemory(): SavedViewMemory | null {
	try {
		const raw = sessionStorage.getItem(VIEW_MEMORY_KEY);
		if (!raw) return null;
		sessionStorage.removeItem(VIEW_MEMORY_KEY);
		return JSON.parse(raw) as SavedViewMemory;
	} catch {
		return null;
	}
}

export function initMarketApp(): void {
	const rawData = readBootstrap();
	if (!rawData) return;
	const data = rawData;

	const catalogKey = normalizeCatalogKey(data.catalogUrl);
	const index = buildQueryIndex(data.packages, data.taxonomy);
	const knownPackageIds = new Set(data.packages.map((p) => p.packageId));

	const initial = readStateFromUrl();
	let activeTab: MarketTab = initial.tab;
	let searchQuery = initial.query;
	let sortMode: MarketSortMode = initial.sort;
	let filters: MarketFilterSelection = initial.filters;
	let drawerDraftFilters: MarketFilterSelection | null = null;
	let sidebarCollapsed = isNarrowScreen();
	let looksExpanded = false;
	let collectionIdx = 0;
	let memberIdx = 0;
	let savedIds = new Set(loadSavedPackageIds(catalogKey));

	// DOM references
	const homeView = document.getElementById('market-home-view');
	const browseView = document.getElementById('market-browse-view');
	const tabButtons = Array.from(document.querySelectorAll<HTMLButtonElement>('[data-market-tab]'));
	const savedCountBadges = Array.from(document.querySelectorAll<HTMLElement>('[data-saved-count]'));
	const searchForm = document.getElementById('topbar-search-form') as HTMLFormElement | null;
	const searchInput = document.getElementById('market-search-input') as HTMLInputElement | null;
	const searchClearBtn = document.getElementById('market-search-clear') as HTMLButtonElement | null;

	const browseHeading = document.getElementById('browse-heading');
	const browseCount = document.getElementById('browse-result-count');
	const sortSelect = document.getElementById('browse-sort-select') as HTMLSelectElement | null;
	const toggleFiltersBtn = document.getElementById('toggle-filters-btn') as HTMLButtonElement | null;
	const toggleFiltersLabel = document.getElementById('toggle-filters-label');
	const browseLayout = document.getElementById('browse-layout');
	const filterSidebar = document.getElementById('filter-sidebar');
	const filterGroupsHost = document.getElementById('filter-groups-host');
	const activeChipsBar = document.getElementById('active-filters-bar');
	const activeChipsHost = document.getElementById('active-filters-chips');
	const browseGrid = document.getElementById('browse-effect-grid');
	const browseCards = browseGrid
		? Array.from(browseGrid.querySelectorAll<HTMLElement>('[data-effect-card]'))
		: [];
	const browseCardMap = new Map<string, HTMLElement>();
	for (const card of browseCards) {
		const slug = card.dataset.slug;
		if (slug) browseCardMap.set(slug, card);
	}

	const emptyStateBox = document.getElementById('browse-empty-state');
	const emptyTitle = document.getElementById('browse-empty-title');
	const emptyDesc = document.getElementById('browse-empty-desc');
	const emptyResetFiltersBtn = document.getElementById('empty-reset-filters-btn');
	const emptyResetSearchBtn = document.getElementById('empty-reset-search-btn');
	const removedSavedBox = document.getElementById('saved-removed-box');
	const removedSavedList = document.getElementById('saved-removed-list');

	// Narrow-screen drawer
	const drawerBackdrop = document.getElementById('filter-drawer-backdrop');
	const drawerEl = document.getElementById('filter-drawer');
	const drawerGroupsHost = document.getElementById('drawer-filter-groups-host');
	const drawerPreviewCount = document.getElementById('drawer-preview-count');
	const drawerApplyBtn = document.getElementById('drawer-apply-btn');
	const drawerCancelBtns = Array.from(document.querySelectorAll<HTMLButtonElement>('[data-drawer-cancel]'));
	const drawerResetBtn = document.getElementById('drawer-reset-btn');

	// Hero spotlight elements
	const spotlightEl = document.getElementById('hero-spotlight');
	const spotlightVideo = document.getElementById('spotlight-video') as HTMLVideoElement | null;
	const spotlightPoster = document.getElementById('spotlight-poster') as HTMLImageElement | null;
	const spotlightPlayBtn = document.getElementById('spotlight-play-btn') as HTMLButtonElement | null;
	const spotlightDetailLink = document.getElementById('spotlight-detail-link') as HTMLAnchorElement | null;
	const spotlightDetailName = document.getElementById('spotlight-detail-name');
	const spotlightProgress = document.getElementById('spotlight-progress');
	const spotlightTitle = document.getElementById('spotlight-title');
	const spotlightSummary = document.getElementById('spotlight-summary');
	const spotlightTrackList = document.getElementById('spotlight-track-list');
	const spotlightPrevBtn = document.getElementById('spotlight-prev-btn');
	const spotlightNextBtn = document.getElementById('spotlight-next-btn');

	// Single active video policy across the entire page
	let hoverTimer: number | null = null;
	let activeHoverVideo: HTMLVideoElement | null = null;
	let activeHoverCard: HTMLElement | null = null;

	function stopHoverPreview(): void {
		if (hoverTimer !== null) {
			window.clearTimeout(hoverTimer);
			hoverTimer = null;
		}
		if (activeHoverVideo) {
			activeHoverVideo.pause();
			activeHoverVideo.removeAttribute('src');
			activeHoverVideo.load();
			activeHoverVideo.remove();
			activeHoverVideo = null;
		}
		if (activeHoverCard) {
			activeHoverCard.classList.remove('is-playing');
			activeHoverCard = null;
		}
	}

	function pauseSpotlightVideo(): void {
		if (spotlightVideo && !spotlightVideo.paused) {
			spotlightVideo.pause();
		}
	}

	function syncSpotlightPlayIcon(): void {
		if (!spotlightPlayBtn || !spotlightVideo) return;
		const isPlaying = !spotlightVideo.paused && !spotlightVideo.ended;
		spotlightPlayBtn.replaceChildren(createIconSvg(isPlaying ? 'pause' : 'play', 18));
		spotlightPlayBtn.setAttribute('aria-label', isPlaying ? '暂停预览' : '播放预览');
		spotlightPlayBtn.setAttribute('title', isPlaying ? '暂停预览' : '播放预览');
	}

	function renderSpotlight(autoPlay: boolean): void {
		if (!spotlightEl || data.collections.length === 0) return;
		collectionIdx = ((collectionIdx % data.collections.length) + data.collections.length) % data.collections.length;
		const collection = data.collections[collectionIdx];
		memberIdx = Math.max(0, Math.min(memberIdx, collection.members.length - 1));
		const member = collection.members[memberIdx];
		if (!member) return;

		spotlightEl.dataset.collectionIndex = String(collectionIdx);
		if (spotlightProgress) {
			spotlightProgress.textContent = `主题选集 · ${collectionIdx + 1} / ${data.collections.length}`;
		}
		if (spotlightTitle) spotlightTitle.textContent = collection.title;
		if (spotlightSummary) spotlightSummary.textContent = collection.summary;
		if (spotlightDetailLink) {
			spotlightDetailLink.href = member.detailUrl;
			spotlightDetailLink.setAttribute('aria-label', `查看 ${member.name} 详情`);
		}
		if (spotlightDetailName) spotlightDetailName.textContent = member.displayTitle;

		if (spotlightPoster) {
			if (member.coverUrl) {
				spotlightPoster.src = member.coverUrl;
				spotlightPoster.hidden = false;
			} else {
				spotlightPoster.hidden = true;
			}
		}

		if (spotlightVideo) {
			stopHoverPreview();
			spotlightVideo.pause();
			if (member.previewUrl) {
				spotlightVideo.hidden = false;
				spotlightVideo.poster = member.coverUrl ?? '';
				if (spotlightVideo.getAttribute('src') !== member.previewUrl) {
					spotlightVideo.src = member.previewUrl;
				}
				const shouldPlay = autoPlay && activeTab === 'home' && !prefersReducedMotion() && !document.hidden;
				if (shouldPlay) {
					spotlightVideo.play().catch(() => {
						// 浏览器限制自动播放时保留静态封面
					});
				}
			} else {
				spotlightVideo.removeAttribute('src');
				spotlightVideo.hidden = true;
			}
			syncSpotlightPlayIcon();
		}

		if (spotlightTrackList) {
			spotlightTrackList.textContent = '';
			collection.members.forEach((m, i) => {
				const btn = document.createElement('button');
				btn.type = 'button';
				btn.className = `spotlight-track${i === memberIdx ? ' is-active' : ''}`;
				btn.setAttribute('aria-pressed', String(i === memberIdx));

				const indexSpan = document.createElement('span');
				indexSpan.className = 'spotlight-track-index';
				if (i === memberIdx) {
					indexSpan.appendChild(createIconSvg('play', 16));
				} else {
					indexSpan.textContent = String(i + 1).padStart(2, '0');
				}

				const useSpan = document.createElement('span');
				useSpan.className = 'spotlight-track-use';
				useSpan.textContent = m.primaryUseLabel;

				const nameSpan = document.createElement('span');
				nameSpan.className = 'spotlight-track-name';
				nameSpan.textContent = m.displayTitle;

				btn.append(indexSpan, useSpan, nameSpan);
				btn.addEventListener('click', () => {
					memberIdx = i;
					renderSpotlight(true);
				});
				spotlightTrackList.appendChild(btn);
			});
		}
	}

	function syncSavedButtons(): void {
		const count = savedIds.size;
		for (const badge of savedCountBadges) {
			badge.textContent = String(count);
			badge.hidden = count === 0;
		}
		document.querySelectorAll<HTMLButtonElement>('[data-save-btn]').forEach((btn) => {
			const pkgId = btn.dataset.saveBtn;
			if (!pkgId) return;
			const isSaved = savedIds.has(pkgId);
			btn.setAttribute('aria-pressed', String(isSaved));
			btn.classList.toggle('is-saved', isSaved);
			const offIcon = btn.querySelector<HTMLElement>('[data-save-icon="off"]');
			const onIcon = btn.querySelector<HTMLElement>('[data-save-icon="on"]');
			if (offIcon) offIcon.hidden = isSaved;
			if (onIcon) onIcon.hidden = !isSaved;
			const titleAttr = btn.getAttribute('aria-label') || '';
			const cleanName = titleAttr.replace(/^(取消收藏|收藏)\s*/, '');
			btn.setAttribute('aria-label', `${isSaved ? '取消收藏' : '收藏'} ${cleanName}`.trim());
			btn.setAttribute('title', isSaved ? '取消收藏' : '收藏');
		});
	}

	function getFacetLabel(group: FilterGroupKey, id: string): string {
		return index.facetLabels[group].get(id) ?? id;
	}

	function toggleFilterValue(target: MarketFilterSelection, group: FilterGroupKey, id: string): void {
		const list = target[group];
		const idx = list.indexOf(id);
		if (idx >= 0) {
			list.splice(idx, 1);
		} else {
			list.push(id);
		}
	}

	function buildFacetGroupsDom(
		host: HTMLElement,
		result: MarketQueryResult,
		targetFilters: MarketFilterSelection,
		onToggle: (group: FilterGroupKey, id: string) => void,
		onReset: () => void,
	): void {
		host.textContent = '';

		const groupConfigs: Array<{ key: FilterGroupKey; title: string; style: 'list' | 'chips' }> = [
			{ key: 'uses', title: '创作用途', style: 'list' },
			{ key: 'looks', title: '视觉特征', style: 'chips' },
			{ key: 'format', title: '预览通道', style: 'list' },
			{ key: 'exp', title: '包含导出项', style: 'list' },
			{ key: 'req', title: '运行能力依赖', style: 'list' },
			{ key: 'transparentSafe', title: '透明导出兼容', style: 'list' },
		];

		for (const cfg of groupConfigs) {
			const options: FacetOption[] = result.facets[cfg.key];
			if (options.length === 0) continue;

			const section = document.createElement('section');
			section.className = 'filter-group';

			const h4 = document.createElement('h4');
			h4.className = 'filter-group-title';
			h4.textContent = cfg.title;
			section.appendChild(h4);

			if (cfg.style === 'list') {
				const list = document.createElement('div');
				list.className = 'filter-option-list';
				for (const opt of options) {
					const btn = document.createElement('button');
					btn.type = 'button';
					btn.className = `filter-option${opt.selected ? ' is-selected' : ''}`;
					btn.setAttribute('aria-pressed', String(opt.selected));
					if (opt.count === 0 && !opt.selected) btn.disabled = true;

					const labelSpan = document.createElement('span');
					labelSpan.textContent = opt.label;
					const countSpan = document.createElement('span');
					countSpan.className = 'filter-option-count';
					countSpan.textContent = String(opt.count);

					btn.append(labelSpan, countSpan);
					btn.addEventListener('click', () => onToggle(cfg.key, opt.id));
					list.appendChild(btn);
				}
				section.appendChild(list);
			} else {
				const chips = document.createElement('div');
				chips.className = 'filter-chip-wrap';
				const selectedCount = options.filter((o) => o.selected).length;
				const needsToggle = options.length > LOOKS_COLLAPSED_LIMIT;
				const visibleLimit = looksExpanded ? options.length : Math.max(LOOKS_COLLAPSED_LIMIT, selectedCount);

				let shown = 0;
				for (const opt of options) {
					if (!looksExpanded && !opt.selected && shown >= visibleLimit) continue;
					shown++;
					const btn = document.createElement('button');
					btn.type = 'button';
					btn.className = `md-chip md-chip-sm${opt.selected ? ' is-selected' : ''}`;
					btn.setAttribute('aria-pressed', String(opt.selected));
					if (opt.count === 0 && !opt.selected) btn.disabled = true;

					const labelSpan = document.createElement('span');
					labelSpan.textContent = opt.label;
					const countSpan = document.createElement('span');
					countSpan.className = 'chip-count';
					countSpan.textContent = String(opt.count);

					btn.append(labelSpan, countSpan);
					btn.addEventListener('click', () => onToggle(cfg.key, opt.id));
					chips.appendChild(btn);
				}

				section.appendChild(chips);

				if (needsToggle) {
					const moreBtn = document.createElement('button');
					moreBtn.type = 'button';
					moreBtn.className = 'filter-more-btn';
					moreBtn.textContent = looksExpanded ? '收起部分特征' : `展开全部特征（${options.length}）`;
					moreBtn.addEventListener('click', () => {
						looksExpanded = !looksExpanded;
						if (drawerDraftFilters) {
							renderDrawerContent();
						} else {
							renderBrowse();
						}
					});
					section.appendChild(moreBtn);
				}
			}

			host.appendChild(section);
		}

		if (hasActiveFilters(targetFilters)) {
			const resetWrap = document.createElement('div');
			resetWrap.className = 'filter-group-reset-mobile';
			const resetBtn = document.createElement('button');
			resetBtn.type = 'button';
			resetBtn.className = 'filter-reset-link';
			resetBtn.textContent = '重置筛选条件';
			resetBtn.addEventListener('click', onReset);
			resetWrap.appendChild(resetBtn);
			host.appendChild(resetWrap);
		}
	}

	function renderActiveChips(): void {
		if (!activeChipsBar || !activeChipsHost) return;
		activeChipsHost.textContent = '';

		const entries: Array<{ group: FilterGroupKey; id: string; label: string }> = [];
		for (const key of QUERY_FILTER_KEYS) {
			for (const id of filters[key]) {
				entries.push({ group: key, id, label: getFacetLabel(key, id) });
			}
		}

		if (entries.length === 0) {
			activeChipsBar.hidden = true;
			return;
		}
		activeChipsBar.hidden = false;

		for (const entry of entries) {
			const btn = document.createElement('button');
			btn.type = 'button';
			btn.className = 'md-chip md-chip-sm is-selected';
			btn.setAttribute('aria-label', `移除筛选条件：${entry.label}`);
			const text = document.createElement('span');
			text.textContent = entry.label;
			btn.append(text, createIconSvg('close', 14));
			btn.addEventListener('click', () => {
				toggleFilterValue(filters, entry.group, entry.id);
				writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
				renderBrowse();
			});
			activeChipsHost.appendChild(btn);
		}

		const clearBtn = document.createElement('button');
		clearBtn.type = 'button';
		clearBtn.className = 'filter-reset-link';
		clearBtn.textContent = '清除筛选';
		clearBtn.addEventListener('click', () => {
			filters = createEmptyFilters();
			writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
			renderBrowse();
		});
		activeChipsHost.appendChild(clearBtn);
	}

	function renderRemovedSavedNotice(): string[] {
		const removed = Array.from(savedIds).filter((id) => !knownPackageIds.has(id));
		if (!removedSavedBox || !removedSavedList) return removed;
		if (activeTab !== 'saved' || removed.length === 0) {
			removedSavedBox.hidden = true;
			return removed;
		}
		removedSavedBox.hidden = false;
		removedSavedList.textContent = '';
		for (const pkgId of removed) {
			const item = document.createElement('div');
			item.className = 'removed-saved-item';
			const code = document.createElement('code');
			code.className = 'mono';
			code.textContent = pkgId;
			const rmBtn = document.createElement('button');
			rmBtn.type = 'button';
			rmBtn.className = 'md-btn md-btn-text md-btn-sm';
			rmBtn.append(createIconSvg('delete', 15));
			const label = document.createElement('span');
			label.textContent = '移除';
			rmBtn.appendChild(label);
			rmBtn.addEventListener('click', () => {
				savedIds.delete(pkgId);
				savePackageIds(catalogKey, savedIds);
				syncSavedButtons();
				renderBrowse();
			});
			item.append(code, rmBtn);
			removedSavedList.appendChild(item);
		}
		return removed;
	}

	function syncSortSelect(): void {
		if (!sortSelect) return;
		const hasQuery = normalizeQueryText(searchQuery).length > 0;
		sortSelect.textContent = '';
		const optAuto = document.createElement('option');
		optAuto.value = 'auto';
		optAuto.textContent = hasQuery ? '相关度排序' : '推荐顺序';
		sortSelect.appendChild(optAuto);
		if (hasQuery) {
			const optRec = document.createElement('option');
			optRec.value = 'recommended';
			optRec.textContent = '推荐顺序';
			sortSelect.appendChild(optRec);
		}
		const optName = document.createElement('option');
		optName.value = 'name';
		optName.textContent = '名称排序';
		sortSelect.appendChild(optName);

		sortSelect.value = !hasQuery && sortMode === 'recommended' ? 'auto' : sortMode;
	}

	function renderBrowse(): void {
		if (!browseView || !browseGrid) return;
		const allowedPackageIds = activeTab === 'saved' ? savedIds : null;
		const result = runMarketQuery(index, {
			query: searchQuery,
			sort: sortMode,
			filters,
			allowedPackageIds,
		});

		const removed = renderRemovedSavedNotice();
		const activeSavedCount = Array.from(savedIds).filter((id) => knownPackageIds.has(id)).length;
		const hasQuery = normalizeQueryText(searchQuery).length > 0;
		const filtering = hasActiveFilters(filters);

		if (browseHeading) {
			browseHeading.textContent = activeTab === 'saved' ? '我的收藏' : hasQuery ? '搜索结果' : '全部效果';
		}
		if (browseCount) {
			browseCount.textContent = `${result.items.length} 款`;
		}

		syncSortSelect();

		if (filterGroupsHost) {
			buildFacetGroupsDom(
				filterGroupsHost,
				result,
				filters,
				(group, id) => {
					toggleFilterValue(filters, group, id);
					writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
					renderBrowse();
				},
				() => {
					filters = createEmptyFilters();
					writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
					renderBrowse();
				},
			);
		}

		// 若没有任何可用筛选组（例如空收藏页），隐藏侧栏与筛选切换按钮
		const hasAnyFacetGroup = Boolean(filterGroupsHost && filterGroupsHost.children.length > 0);
		if (browseLayout && filterSidebar && toggleFiltersBtn && toggleFiltersLabel) {
			if (!hasAnyFacetGroup) {
				browseLayout.classList.add('is-sidebar-collapsed');
				filterSidebar.hidden = true;
				toggleFiltersBtn.hidden = true;
			} else {
				toggleFiltersBtn.hidden = false;
				const showSidebar = !isNarrowScreen() && !sidebarCollapsed;
				browseLayout.classList.toggle('is-sidebar-collapsed', !showSidebar);
				filterSidebar.hidden = !showSidebar;
				toggleFiltersBtn.setAttribute(
					'aria-expanded',
					String(isNarrowScreen() ? Boolean(drawerDraftFilters) : showSidebar),
				);
				toggleFiltersLabel.textContent = isNarrowScreen()
					? filtering
						? '筛选（已选）'
						: '筛选'
					: showSidebar
						? '收起筛选'
						: '展开筛选';
			}
		}

		renderActiveChips();

		// 按查询结果顺序重排并显示/隐藏 DOM 卡片（复用已渲染节点，无闪烁）
		const visibleSlugs = new Set(result.items.map((item) => item.pkg.slug));
		const frag = document.createDocumentFragment();
		for (const item of result.items) {
			const card = browseCardMap.get(item.pkg.slug);
			if (card) {
				card.hidden = false;
				frag.appendChild(card);
			}
		}
		for (const card of browseCards) {
			const slug = card.dataset.slug;
			if (!slug || !visibleSlugs.has(slug)) {
				card.hidden = true;
				frag.appendChild(card);
			}
		}
		browseGrid.appendChild(frag);
		browseGrid.hidden = result.items.length === 0;

		if (emptyStateBox && emptyTitle && emptyDesc) {
			if (result.items.length > 0) {
				emptyStateBox.hidden = true;
			} else {
				emptyStateBox.hidden = false;
				if (activeTab === 'saved' && savedIds.size === 0) {
					emptyTitle.textContent = '还没有收藏任何效果';
					emptyDesc.textContent = '在效果卡片或详情页点击书签按钮，即可把喜欢的效果留在这里方便对比。';
				} else if (activeTab === 'saved' && activeSavedCount === 0 && removed.length > 0) {
					emptyTitle.textContent = '当前收藏的效果均已下架';
					emptyDesc.textContent = '上方列出了已失效的包 ID，你可以逐项移除后继续浏览其他效果。';
				} else {
					emptyTitle.textContent = '没有匹配当前条件的效果';
					emptyDesc.textContent = '可以尝试精简关键词，或移除部分筛选条件。';
				}
				if (emptyResetFiltersBtn) emptyResetFiltersBtn.hidden = !filtering;
				if (emptyResetSearchBtn) emptyResetSearchBtn.hidden = !hasQuery;
			}
		}
	}

	function renderDrawerContent(): void {
		if (!drawerGroupsHost || !drawerDraftFilters) return;
		const allowedPackageIds = activeTab === 'saved' ? savedIds : null;
		const draftResult = runMarketQuery(index, {
			query: searchQuery,
			sort: sortMode,
			filters: drawerDraftFilters,
			allowedPackageIds,
		});
		if (drawerPreviewCount) {
			drawerPreviewCount.textContent = `查看 ${draftResult.items.length} 款结果`;
		}
		buildFacetGroupsDom(
			drawerGroupsHost,
			draftResult,
			drawerDraftFilters,
			(group, id) => {
				if (!drawerDraftFilters) return;
				toggleFilterValue(drawerDraftFilters, group, id);
				renderDrawerContent();
			},
			() => {
				drawerDraftFilters = createEmptyFilters();
				renderDrawerContent();
			},
		);
	}

	function openFilterDrawer(): void {
		if (!drawerEl || !drawerBackdrop) return;
		drawerDraftFilters = cloneFilters(filters);
		drawerBackdrop.hidden = false;
		drawerEl.hidden = false;
		document.body.classList.add('is-drawer-open');
		renderDrawerContent();
		toggleFiltersBtn?.setAttribute('aria-expanded', 'true');
		drawerEl.focus({ preventScroll: true });
	}

	function closeFilterDrawer(apply: boolean): void {
		if (!drawerEl || !drawerBackdrop) return;
		if (apply && drawerDraftFilters) {
			filters = cloneFilters(drawerDraftFilters);
			writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
		}
		drawerDraftFilters = null;
		drawerEl.hidden = true;
		drawerBackdrop.hidden = true;
		document.body.classList.remove('is-drawer-open');
		toggleFiltersBtn?.setAttribute('aria-expanded', 'false');
		renderBrowse();
		toggleFiltersBtn?.focus({ preventScroll: true });
	}

	function syncSearchControls(): void {
		if (searchInput && searchInput.value !== searchQuery) {
			searchInput.value = searchQuery;
		}
		if (searchClearBtn) {
			searchClearBtn.hidden = searchQuery.length === 0;
		}
	}

	function syncTabButtons(): void {
		for (const btn of tabButtons) {
			const isCurrent = btn.dataset.marketTab === activeTab;
			if (isCurrent) {
				btn.setAttribute('aria-current', 'page');
			} else {
				btn.removeAttribute('aria-current');
			}
			btn.classList.toggle('is-active', isCurrent);
		}
	}

	function renderPage(scrollToTop = false): void {
		stopHoverPreview();
		syncTabButtons();
		syncSearchControls();
		syncSavedButtons();

		const isHome = activeTab === 'home';
		if (homeView) homeView.hidden = !isHome;
		if (browseView) browseView.hidden = isHome;

		if (isHome) {
			renderSpotlight(true);
		} else {
			pauseSpotlightVideo();
			renderBrowse();
		}

		if (scrollToTop) {
			window.scrollTo({ top: 0 });
		}
	}

	function switchTab(nextTab: MarketTab, resetAll = false): void {
		activeTab = nextTab;
		if (resetAll) {
			searchQuery = '';
			filters = createEmptyFilters();
			sortMode = 'auto';
		}
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
		renderPage(true);
	}

	// Event wiring: tabs
	for (const btn of tabButtons) {
		btn.addEventListener('click', () => {
			const tab = btn.dataset.marketTab as MarketTab;
			if (tab === 'home' || tab === 'all' || tab === 'saved') {
				switchTab(tab, tab === 'home');
			}
		});
	}

	// Brand logo returns home
	document.querySelectorAll<HTMLAnchorElement>('[data-market-nav="home"]').forEach((link) => {
		link.addEventListener('click', (e) => {
			e.preventDefault();
			switchTab('home', true);
		});
	});

	// Search input
	searchForm?.addEventListener('submit', (e) => {
		e.preventDefault();
		if (activeTab === 'home') {
			activeTab = 'all';
		}
		searchQuery = searchInput?.value ?? '';
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters }, true);
		renderPage(true);
	});

	searchInput?.addEventListener('input', () => {
		searchQuery = searchInput.value;
		if (activeTab === 'home' && searchQuery.trim().length > 0) {
			activeTab = 'all';
			sortMode = 'auto';
		}
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters }, true);
		renderPage(false);
	});

	searchClearBtn?.addEventListener('click', () => {
		searchQuery = '';
		syncSearchControls();
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters }, true);
		renderPage(false);
		searchInput?.focus();
	});

	// Sort select
	sortSelect?.addEventListener('change', () => {
		sortMode = (sortSelect.value as MarketSortMode) || 'auto';
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters }, true);
		renderBrowse();
	});

	// Sidebar / drawer toggle
	toggleFiltersBtn?.addEventListener('click', () => {
		if (isNarrowScreen()) {
			openFilterDrawer();
		} else {
			sidebarCollapsed = !sidebarCollapsed;
			renderBrowse();
		}
	});

	drawerApplyBtn?.addEventListener('click', () => closeFilterDrawer(true));
	drawerResetBtn?.addEventListener('click', () => {
		drawerDraftFilters = createEmptyFilters();
		renderDrawerContent();
	});
	for (const cancelBtn of drawerCancelBtns) {
		cancelBtn.addEventListener('click', () => closeFilterDrawer(false));
	}
	drawerBackdrop?.addEventListener('click', () => closeFilterDrawer(false));

	document.addEventListener('keydown', (e) => {
		if (e.key === 'Escape' && drawerDraftFilters) {
			closeFilterDrawer(false);
		}
	});

	// Empty state recovery buttons
	emptyResetFiltersBtn?.addEventListener('click', () => {
		filters = createEmptyFilters();
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
		renderBrowse();
	});
	emptyResetSearchBtn?.addEventListener('click', () => {
		searchQuery = '';
		syncSearchControls();
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
		renderBrowse();
	});
	document.querySelectorAll<HTMLButtonElement>('[data-browse-all-btn]').forEach((btn) => {
		btn.addEventListener('click', () => switchTab('all', true));
	});

	// Inline reset filters button inside sidebar header
	document.getElementById('sidebar-reset-filters-btn')?.addEventListener('click', () => {
		filters = createEmptyFilters();
		writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
		renderBrowse();
	});

	// Filter shortcut links (home pills, shelf "查看全部", card tag links)
	document.addEventListener('click', (e) => {
		const target = e.target as HTMLElement | null;
		const filterLink = target?.closest<HTMLAnchorElement>('[data-filter-link]');
		if (filterLink) {
			e.preventDefault();
			const group = filterLink.dataset.filterGroup as FilterGroupKey | undefined;
			const id = filterLink.dataset.filterId;
			if (!group || !id) return;
			const nextFilters = createEmptyFilters();
			nextFilters[group] = [id];
			activeTab = 'all';
			searchQuery = '';
			filters = nextFilters;
			sortMode = 'auto';
			writeStateToUrl({ tab: activeTab, query: searchQuery, sort: sortMode, filters });
			renderPage(true);
			return;
		}

		const saveBtn = target?.closest<HTMLButtonElement>('[data-save-btn]');
		if (saveBtn) {
			e.preventDefault();
			e.stopPropagation();
			const pkgId = saveBtn.dataset.saveBtn;
			if (!pkgId) return;
			const result = toggleSavedPackageId(catalogKey, pkgId);
			savedIds = new Set(result.list);
			syncSavedButtons();
			if (activeTab === 'saved') {
				renderBrowse();
			}
			return;
		}

		// Record scroll & focus anchor before leaving for detail page
		const cardLink = target?.closest<HTMLAnchorElement>('[data-card-link]');
		if (cardLink) {
			const card = cardLink.closest<HTMLElement>('[data-effect-card]');
			saveViewMemory({
				scrollY: window.scrollY,
				focusSlug: card?.dataset.slug ?? null,
				urlSearch: window.location.search,
				collectionIndex: collectionIdx,
				memberIndex: memberIdx,
			});
		}
	});

	// Spotlight controls
	spotlightPrevBtn?.addEventListener('click', () => {
		collectionIdx--;
		memberIdx = 0;
		renderSpotlight(true);
	});
	spotlightNextBtn?.addEventListener('click', () => {
		collectionIdx++;
		memberIdx = 0;
		renderSpotlight(true);
	});
	spotlightPlayBtn?.addEventListener('click', () => {
		if (!spotlightVideo || !spotlightVideo.src) return;
		if (spotlightVideo.paused) {
			stopHoverPreview();
			spotlightVideo.play().catch(() => {});
		} else {
			spotlightVideo.pause();
		}
	});
	spotlightDetailLink?.addEventListener('click', () => {
		saveViewMemory({
			scrollY: window.scrollY,
			focusSlug: data.collections[collectionIdx]?.members[memberIdx]?.slug ?? null,
			urlSearch: window.location.search,
			collectionIndex: collectionIdx,
			memberIndex: memberIdx,
		});
	});
	spotlightVideo?.addEventListener('play', syncSpotlightPlayIcon);
	spotlightVideo?.addEventListener('pause', syncSpotlightPlayIcon);

	// Card hover / keyboard focus delayed video preview (250ms, max 1 video globally)
	const startPreviewForMedia = (mediaEl: HTMLElement, isTouch: boolean) => {
		if (isTouch || prefersReducedMotion() || document.hidden) return;
		const src = mediaEl.dataset.previewSrc;
		if (!src) return;
		const card = mediaEl.closest<HTMLElement>('[data-effect-card]');
		if (!card || card === activeHoverCard) return;

		stopHoverPreview();
		hoverTimer = window.setTimeout(() => {
			if (!mediaEl.isConnected || document.hidden) return;
			pauseSpotlightVideo();
			const video = document.createElement('video');
			video.className = 'card-hover-video';
			video.muted = true;
			video.loop = true;
			video.playsInline = true;
			video.src = src;
			if (mediaEl.dataset.posterSrc) {
				video.poster = mediaEl.dataset.posterSrc;
			}
			activeHoverVideo = video;
			activeHoverCard = card;
			mediaEl.appendChild(video);
			card.classList.add('is-playing');
			video.play().catch(() => {
				stopHoverPreview();
			});
		}, 250);
	};

	document.addEventListener('pointerover', (e) => {
		const target = e.target as HTMLElement | null;
		const mediaEl = target?.closest<HTMLElement>('.card-media');
		if (!mediaEl) return;
		if (e.relatedTarget instanceof Node && mediaEl.contains(e.relatedTarget)) return;
		startPreviewForMedia(mediaEl, (e as PointerEvent).pointerType === 'touch');
	});

	document.addEventListener('pointerout', (e) => {
		const target = e.target as HTMLElement | null;
		const mediaEl = target?.closest<HTMLElement>('.card-media');
		if (!mediaEl) return;
		if (e.relatedTarget instanceof Node && mediaEl.contains(e.relatedTarget)) return;
		stopHoverPreview();
	});

	document.addEventListener('focusin', (e) => {
		const target = e.target as HTMLElement | null;
		const mediaEl = target?.closest<HTMLElement>('.card-media');
		if (!mediaEl) return;
		startPreviewForMedia(mediaEl, false);
	});

	document.addEventListener('focusout', (e) => {
		const target = e.target as HTMLElement | null;
		const mediaEl = target?.closest<HTMLElement>('.card-media');
		if (!mediaEl) return;
		if (e.relatedTarget instanceof Node && mediaEl.contains(e.relatedTarget)) return;
		stopHoverPreview();
	});

	document.addEventListener('visibilitychange', () => {
		if (document.hidden) {
			stopHoverPreview();
			pauseSpotlightVideo();
		}
	});

	// Popstate (browser back/forward)
	window.addEventListener('popstate', () => {
		const next = readStateFromUrl();
		activeTab = next.tab;
		searchQuery = next.query;
		sortMode = next.sort;
		filters = next.filters;
		renderPage(false);
	});

	// Responsive resize adjusts sidebar state cleanly
	let lastNarrow = isNarrowScreen();
	window.addEventListener('resize', () => {
		const nowNarrow = isNarrowScreen();
		if (nowNarrow !== lastNarrow) {
			lastNarrow = nowNarrow;
			if (!nowNarrow && drawerDraftFilters) {
				closeFilterDrawer(false);
			}
			sidebarCollapsed = nowNarrow;
			if (activeTab !== 'home') renderBrowse();
		}
	});

	// Restore view memory when navigating back from detail page
	const memory = consumeViewMemory();
	if (memory && memory.urlSearch === window.location.search) {
		collectionIdx = memory.collectionIndex;
		memberIdx = memory.memberIndex;
	}

	renderPage(false);

	if (memory && memory.urlSearch === window.location.search) {
		requestAnimationFrame(() => {
			window.scrollTo({ top: memory.scrollY });
			if (memory.focusSlug) {
				const selector =
					activeTab === 'home'
						? `#market-home-view [data-effect-card][data-slug="${memory.focusSlug}"] [data-card-link]`
						: `#browse-effect-grid [data-effect-card][data-slug="${memory.focusSlug}"] [data-card-link]`;
				document.querySelector<HTMLElement>(selector)?.focus({ preventScroll: true });
			}
		});
	}
}
