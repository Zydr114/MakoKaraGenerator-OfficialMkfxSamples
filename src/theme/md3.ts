import {
	Hct,
	SchemeTonalSpot,
	TonalPalette,
	argbFromHex,
	hexFromArgb,
	type DynamicScheme,
} from '@material/material-color-utilities';

/** 与 MakoKaraGenerator-App（scheme.ts）及文档站一致的官方品牌种子色 */
export const BRAND_SEED_HEX = '#019BFE';

type StandardTokenMap = Record<string, (scheme: DynamicScheme) => number>;

const STANDARD_TOKENS: StandardTokenMap = {
	primary: (s) => s.primary,
	'on-primary': (s) => s.onPrimary,
	'primary-container': (s) => s.primaryContainer,
	'on-primary-container': (s) => s.onPrimaryContainer,
	secondary: (s) => s.secondary,
	'on-secondary': (s) => s.onSecondary,
	'secondary-container': (s) => s.secondaryContainer,
	'on-secondary-container': (s) => s.onSecondaryContainer,
	tertiary: (s) => s.tertiary,
	'on-tertiary': (s) => s.onTertiary,
	'tertiary-container': (s) => s.tertiaryContainer,
	'on-tertiary-container': (s) => s.onTertiaryContainer,
	error: (s) => s.error,
	'on-error': (s) => s.onError,
	'error-container': (s) => s.errorContainer,
	'on-error-container': (s) => s.onErrorContainer,
	surface: (s) => s.surface,
	'surface-dim': (s) => s.surfaceDim,
	'surface-bright': (s) => s.surfaceBright,
	'surface-container-lowest': (s) => s.surfaceContainerLowest,
	'surface-container-low': (s) => s.surfaceContainerLow,
	'surface-container': (s) => s.surfaceContainer,
	'surface-container-high': (s) => s.surfaceContainerHigh,
	'surface-container-highest': (s) => s.surfaceContainerHighest,
	'on-surface': (s) => s.onSurface,
	'on-surface-variant': (s) => s.onSurfaceVariant,
	outline: (s) => s.outline,
	'outline-variant': (s) => s.outlineVariant,
	'inverse-surface': (s) => s.inverseSurface,
	'inverse-on-surface': (s) => s.inverseOnSurface,
	'inverse-primary': (s) => s.inversePrimary,
	scrim: (s) => s.scrim,
	shadow: (s) => s.shadow,
};

function buildCssVars(dark: boolean, seed = BRAND_SEED_HEX): string {
	const source = Hct.fromInt(argbFromHex(seed));
	const scheme = new SchemeTonalSpot(source, dark, 0);
	const tertiary = scheme.tertiaryPalette;

	const okPalette = TonalPalette.fromHueAndChroma(150, 46);
	const okContainerPalette = TonalPalette.fromHueAndChroma(150, 18);
	const warnPalette = TonalPalette.fromHueAndChroma(68, 48);
	const warnContainerPalette = TonalPalette.fromHueAndChroma(78, 16);
	const stagePalette = TonalPalette.fromHueAndChroma(tertiary.hue, tertiary.chroma * 0.42);

	const lines: string[] = [];
	for (const [token, getter] of Object.entries(STANDARD_TOKENS)) {
		const hex = hexFromArgb(getter(scheme));
		lines.push(`--md-sys-color-${token}:${hex};`);
	}

	const ext: Record<string, string> = {
		ok: hexFromArgb(okPalette.tone(dark ? 78 : 40)),
		'ok-container': hexFromArgb(okContainerPalette.tone(dark ? 22 : 93)),
		'on-ok-container': hexFromArgb(okPalette.tone(dark ? 90 : 20)),
		warn: hexFromArgb(warnPalette.tone(dark ? 80 : 44)),
		'warn-container': hexFromArgb(warnContainerPalette.tone(dark ? 20 : 94)),
		'on-warn-container': hexFromArgb(warnPalette.tone(dark ? 92 : 22)),
		stage: hexFromArgb(stagePalette.tone(dark ? 8 : 93)),
		'stage-high': hexFromArgb(stagePalette.tone(dark ? 15 : 97)),
		'stage-panel': hexFromArgb(stagePalette.tone(dark ? 14 : 18)),
		'stage-panel-variant': hexFromArgb(stagePalette.tone(dark ? 22 : 25)),
		'on-stage-panel': hexFromArgb(stagePalette.tone(95)),
		'on-stage-panel-muted': hexFromArgb(stagePalette.tone(80)),
		'stage-accent': hexFromArgb(scheme.primaryPalette.tone(82)),
	};

	for (const [token, hex] of Object.entries(ext)) {
		lines.push(`--md-ext-color-${token}:${hex};`);
	}

	lines.push(`color-scheme:${dark ? 'dark' : 'light'};`);
	return lines.join('');
}

/**
 * 构建期生成的 MD3 亮/暗动态色板 CSS，确保零运行时闪烁（FOUC）且与主程序配色同源。
 */
export function generateMd3ThemeCss(): string {
	const lightVars = buildCssVars(false);
	const darkVars = buildCssVars(true);
	return [
		`:root,:root[data-theme="light"]{${lightVars}}`,
		`:root[data-theme="dark"]{${darkVars}}`,
		`@media (prefers-color-scheme:dark){:root:not([data-theme]){${darkVars}}}`,
	].join('\n');
}
