import type { APIRoute } from 'astro';
import { buildMarketCatalogV1 } from '../../../lib/catalog';

export const prerender = true;

export const GET: APIRoute = ({ site }) => {
	const catalog = buildMarketCatalogV1(site);
	return new Response(JSON.stringify(catalog, null, 2) + '\n', {
		headers: {
			'Content-Type': 'application/json; charset=utf-8',
		},
	});
};
