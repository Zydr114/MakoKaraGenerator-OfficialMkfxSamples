/**
 * 官网本地收藏存储（带版本、按规范化目录 URL + packageId 为键）。
 * 自动容错存储不可用、源变更与已下架项。
 */

const STORAGE_KEY = 'mkfx-market-saved-v1';

interface SavedStoreV1 {
	version: 1;
	byCatalog: Record<string, string[]>;
}

function readStore(): SavedStoreV1 {
	try {
		const raw = localStorage.getItem(STORAGE_KEY);
		if (!raw) return { version: 1, byCatalog: {} };
		const parsed = JSON.parse(raw) as Partial<SavedStoreV1>;
		if (parsed?.version !== 1 || !parsed.byCatalog || typeof parsed.byCatalog !== 'object') {
			return { version: 1, byCatalog: {} };
		}
		return { version: 1, byCatalog: parsed.byCatalog };
	} catch {
		return { version: 1, byCatalog: {} };
	}
}

function writeStore(store: SavedStoreV1): void {
	try {
		localStorage.setItem(STORAGE_KEY, JSON.stringify(store));
	} catch {
		// 忽略隐私模式或配额不足等存储异常
	}
}

export function normalizeCatalogKey(catalogUrl: string): string {
	try {
		const url = new URL(catalogUrl, window.location.origin);
		url.hash = '';
		url.search = '';
		return url.toString();
	} catch {
		return catalogUrl;
	}
}

export function loadSavedPackageIds(catalogKey: string): string[] {
	const store = readStore();
	const list = store.byCatalog[catalogKey];
	if (!Array.isArray(list)) return [];
	return Array.from(new Set(list.filter((id): id is string => typeof id === 'string' && id.length > 0)));
}

export function savePackageIds(catalogKey: string, packageIds: Iterable<string>): void {
	const store = readStore();
	store.byCatalog[catalogKey] = Array.from(new Set(packageIds));
	writeStore(store);
}

export function toggleSavedPackageId(catalogKey: string, packageId: string): { saved: boolean; list: string[] } {
	const current = new Set(loadSavedPackageIds(catalogKey));
	let saved = false;
	if (current.has(packageId)) {
		current.delete(packageId);
		saved = false;
	} else {
		current.add(packageId);
		saved = true;
	}
	const list = Array.from(current);
	savePackageIds(catalogKey, list);
	return { saved, list };
}
