import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import type { MkfxInspectPayload } from './types';

function isRequirements(value: unknown): value is string[] {
	return Array.isArray(value) && value.every((id) => typeof id === 'string' && id !== '' && id.trim() === id);
}

/** 只核对清单和归档检查结果。能力授权由 App 负责，市场不按自己的标签表筛选。 */
export function checkedRequirements(declared: unknown, inspected: unknown, source: string): string[] {
	if (!isRequirements(declared) || !isRequirements(inspected)) {
		throw new Error(`[market] manifest.json 与 inspect.json 的顶层 requires 必须为字符串数组，见 ${source}`);
	}
	const expected = new Set(declared);
	if (expected.size !== declared.length || inspected.length !== expected.size ||
		new Set(inspected).size !== expected.size || inspected.some((id) => !expected.has(id))) {
		throw new Error(`[market] manifest.json 与 inspect.json 的顶层 requires 不一致或重复，见 ${source}`);
	}
	return inspected;
}

/** mkfx inspect 必须针对本次分发的归档运行，不能沿用目录检查或旧归档的结果。 */
export function archiveRequirements(manifestPath: string, archivePath: string, inspect: MkfxInspectPayload) {
	const sha256 = createHash('sha256').update(readFileSync(archivePath)).digest('hex');
	if (inspect.sourceKind !== 'archive' || inspect.archiveSha256 !== sha256) {
		throw new Error(`[market] 请对当前归档重新运行 mkfx inspect，见 ${archivePath}`);
	}
	const manifest = JSON.parse(readFileSync(manifestPath, 'utf8'));
	return checkedRequirements(manifest.requires, inspect.requires, archivePath);
}
