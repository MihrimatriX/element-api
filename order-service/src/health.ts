/** Outcome of one dependency probe (PostgreSQL, RabbitMQ). */
export interface HealthCheckResult {
  name: string;
  ok: boolean;
  ms: number;
}

/** JSON body of every /health endpoint. */
export interface HealthReport {
  status: "Healthy" | "Unhealthy";
  checks: HealthCheckResult[];
}

/** Runs every probe and times it; a thrown error counts as unhealthy, and one unhealthy probe is enough. */
export async function runHealthChecks(
  probes: Readonly<Record<string, () => unknown>>,
): Promise<HealthReport> {
  const checks: HealthCheckResult[] = [];
  for (const [name, probe] of Object.entries(probes)) {
    const startedAt = performance.now();
    let ok = true;
    try {
      await probe();
    } catch {
      ok = false;
    }
    checks.push({ name, ok, ms: performance.now() - startedAt });
  }
  return { status: checks.every((check) => check.ok) ? "Healthy" : "Unhealthy", checks };
}
