import { LiveRun } from "@/components/live/LiveRun";

/** Live view for one plan, chosen by the id in the URL; the page is async because Next.js passes route params as a promise. */
export default async function LivePlanPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  return <LiveRun planId={id} />;
}
