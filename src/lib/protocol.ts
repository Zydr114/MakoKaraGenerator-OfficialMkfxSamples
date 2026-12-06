/**
 * MakoKaraGenerator App 自定义深链协议构造器（预留接入契约）。
 *
 * 协议格式：
 *   makokara://market/install?catalog=<catalogUrl>&packageId=<packageId>&slug=<slug>
 *
 * App 端注册 makokara:// 协议后，可根据 catalog URL 拉取权威索引与 SHA-256，
 * 校验后安全下载并导入指定效果包，避免仅凭不可信直链盲目安装。
 */

export interface AppInstallUriParams {
	catalogUrl: string;
	packageId: string;
	slug: string;
}

export function buildAppInstallUri({ catalogUrl, packageId, slug }: AppInstallUriParams): string {
	const query = new URLSearchParams({
		catalog: catalogUrl,
		packageId,
		slug,
	});
	return `makokara://market/install?${query.toString()}`;
}
