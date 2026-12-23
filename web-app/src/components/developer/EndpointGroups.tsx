import { ROUTE_GROUPS } from "./endpoints";
import { MethodBadge } from "./MethodBadge";

/** Every v2 route under its OpenAPI group: path, what it returns and what it accepts. Stacks on narrow screens. */
export function EndpointGroups() {
  return (
    <div className="grid grid-cols-1 gap-4">
      {ROUTE_GROUPS.map((group) => (
        <section key={group.tag} aria-label={group.title} className="panel px-5 pt-5 pb-2 sm:px-6">
          <h3 className="font-sans text-base font-semibold tracking-normal text-ink">
            {group.title}
          </h3>
          <ul className="mt-3">
            {group.routes.map((route) => (
              <li
                key={route.path}
                className="grid grid-cols-1 gap-x-6 gap-y-1.5 border-t border-line py-3 lg:grid-cols-[minmax(0,1.15fr)_minmax(0,1fr)] lg:items-baseline"
              >
                <span className="flex items-baseline gap-3">
                  <MethodBadge method="GET" />
                  <code className="min-w-0 font-mono text-[13px] leading-6 break-words text-ink">
                    {route.path}
                  </code>
                </span>
                <span className="text-sm leading-6 text-ink-2">
                  {route.returns}
                  {route.accepts && (
                    <span className="block text-[13px] text-ink-3">{route.accepts}</span>
                  )}
                </span>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}
