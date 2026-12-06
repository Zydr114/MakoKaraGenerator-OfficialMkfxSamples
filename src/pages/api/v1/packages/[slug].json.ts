import type { APIRoute, GetStaticPaths } from 'astro';
import { buildPackageDetailV1, loadPublishedPackages } from '../../../../lib/catalog';
import type { LoadedMarketPackage } from '../../../../lib/types';

export const prerender = true;

export const getStaticPaths: GetStaticPaths = () => {
	return loadPublishedPackages().map((pkg) => ({
		params: { slug: pkg.slug },
		props: { pkg },
	}));
};

export const GET: APIRoute = ({ props, site }) => {
	const pkg = (props as { pkg: LoadedMarketPackage }).pkg;
	const detail = buildPackageDetailV1(pkg, site);
	return new Response(JSON.stringify(detail, null, 2) + '\n', {
		headers: {
			'Content-Type': 'application/json; charset=utf-8',
		},
	});
};
