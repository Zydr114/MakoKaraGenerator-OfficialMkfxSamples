// @ts-check
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { defineConfig } from 'astro/config';

const require = createRequire(import.meta.url);

/**
 * 兼容 Linux ntfs3 数据盘：
 * ntfs3 会把路径中的冒号视为 NTFS Alternate Data Stream，导致 Vite 内置解析器把
 * `astro:assets`、`astro:toolbar:internal` 等虚拟模块误判为已存在的 `astro` 包目录并截胡。
 * 仅在检测到当前文件系统存在该现象时激活，在 ext4 / CI / Cloudflare Pages 上自动跳过。
 */
function ntfs3AstroVirtualModuleFix() {
	const astroPkgDir = path.dirname(require.resolve('astro/package.json'));
	const hasColonAdsQuirk = fs.existsSync(
		path.join(path.dirname(astroPkgDir), 'astro:assets', 'package.json'),
	);
	if (!hasColonAdsQuirk) return null;

	/** @type {Array<any>} */
	let fallbackPlugins = [];

	/** @param {any} filter @param {string} id @returns {boolean} */
	const matchesFilter = (filter, id) => {
		if (!filter) return false;
		if (filter instanceof RegExp) return filter.test(id);
		if (typeof filter === 'string') return filter === id;
		if (Array.isArray(filter)) return filter.some((item) => matchesFilter(item, id));
		return false;
	};

	return {
		name: 'mkg:ntfs3-astro-virtual-fix',
		enforce: /** @type {const} */ ('pre'),
		configEnvironment(/** @type {string} */ name) {
			if (name !== 'client') {
				return {
					resolve: {
						noExternal: [/^astro:/],
					},
				};
			}
		},
		configResolved(/** @type {any} */ config) {
			fallbackPlugins = config.plugins;
		},
		async resolveId(
			/** @type {string} */ id,
			/** @type {string | undefined} */ importer,
			/** @type {any} */ options,
		) {
			if (!id.startsWith('astro:') || id.includes('/')) return null;
			const plugins = /** @type {any} */ (this).environment?.plugins ?? fallbackPlugins;
			for (const plugin of plugins) {
				if (!plugin || plugin.name === 'mkg:ntfs3-astro-virtual-fix' || !plugin.resolveId) continue;
				if (
					typeof plugin.name !== 'string' ||
					(!plugin.name.startsWith('astro:') && !plugin.name.startsWith('astro-'))
				) {
					continue;
				}
				const filter = typeof plugin.resolveId === 'object' ? plugin.resolveId.filter?.id : undefined;
				if (!matchesFilter(filter, id)) continue;
				const hook =
					typeof plugin.resolveId === 'function' ? plugin.resolveId : plugin.resolveId.handler;
				const result = await hook.call(this, id, importer, options);
				if (result) return result;
			}
			return null;
		},
	};
}

/**
 * `@material/material-color-utilities@0.4.0` 内部存在无 `.js` 后缀的相对导入，
 * 在 Astro 7 的 prerender / ssr 环境中若按外部依赖交由 Node 原生 ESM 加载会报错，
 * 通过 Vite Environment API 在非 client 环境下强制内联打包，确保本地与 CI 均稳定构建。
 */
function bundleMaterialColorUtilities() {
	return {
		name: 'mkg:bundle-mcu',
		configEnvironment(/** @type {string} */ name) {
			if (name !== 'client') {
				return {
					resolve: {
						noExternal: ['@material/material-color-utilities'],
					},
				};
			}
		},
	};
}

/**
 * 多站点部署支持（与 MakoKaraGenerator-Page 保持一致）：
 * - 自定义域名 / Cloudflare Pages（默认）：base = '/'，通过 SITE_URL 指定线上源站
 * - GitHub Pages（子路径模式）：
 *   SITE_URL=https://zydr114.github.io BASE_PATH=/MakoKaraGenerator-OfficialMkfxSamples
 */
const siteUrl = (process.env.SITE_URL || 'https://zydr114.github.io').replace(/\/+$/, '');
const rawBase = process.env.BASE_PATH || '/';
const basePath = rawBase === '/' ? '/' : `/${rawBase.replace(/^\/+|\/+$/g, '')}`;

export default defineConfig({
	site: siteUrl,
	base: basePath,
	output: 'static',
	trailingSlash: 'ignore',
	vite: {
		optimizeDeps: {
			exclude: ['astro:toolbar:internal'],
		},
		plugins: [bundleMaterialColorUtilities(), ntfs3AstroVirtualModuleFix()].filter(Boolean),
	},
});
