/**
 * 统一的站内路径与线上绝对 URL 构造器。
 * 同时兼容自定义域根路径（BASE_PATH=/）与 GitHub Pages 子路径（BASE_PATH=/MakoKaraGenerator-OfficialMkfxSamples）。
 */

export function getBasePath(): string {
	const base = import.meta.env.BASE_URL || '/';
	if (base === '/') return '/';
	return `/${base.replace(/^\/+|\/+$/g, '')}/`;
}

export function withBase(subpath: string): string {
	const base = getBasePath();
	const clean = subpath.replace(/^\/+/, '');
	if (!clean) return base;
	return `${base}${clean}`;
}

export function getSiteOrigin(site?: URL): string {
	const raw = site?.toString() || import.meta.env.SITE || 'https://zydr114.github.io';
	return raw.replace(/\/+$/, '');
}

export function toAbsoluteUrl(subpath: string, site?: URL): string {
	const origin = getSiteOrigin(site);
	const rel = withBase(subpath);
	return `${origin}${rel}`;
}
