import { backendRequest, backendUnreachable, relayPassThrough } from "../../../../backend";

type Context = { params: Promise<{ name: string }> };

/** Proxies a change to one machine's context setting to the backend, after checking the machine name is well formed. */
export async function PATCH(request: Request, { params }: Context) {
  const { name } = await params;
  if (!/^[a-z0-9][a-z0-9-]{0,31}$/.test(name)) return new Response("Not found", { status: 404 });
  try {
    const upstream = await backendRequest(`/api/fleet-config/nodes/${encodeURIComponent(name)}/context`, {
      method: "PATCH",
      headers: { "content-type": "application/json" },
      body: await request.text(),
      cache: "no-store",
    });
    return await relayPassThrough(upstream);
  } catch {
    return backendUnreachable();
  }
}
