<?php

namespace App\Http\Controllers;

use App\Services\AgentUpdateService;
use Illuminate\Http\Request;

class AgentUpdateController extends Controller
{
    public function __construct(private readonly AgentUpdateService $updateService)
    {
    }

    /**
     * Public endpoint for edge agents to check latest version and active force-update policy.
     * GET /api/agent/version?plant=...&line=...&side=...&current_version=...
     */
    public function version(Request $request)
    {
        $plant = $request->query('plant');
        $line = $request->query('line');
        $side = $request->query('side');
        $currentVersion = $request->query('current_version');

        return response()->json(
            $this->updateService->resolveUpdatePayload($plant, $line, $side, $currentVersion),
            200
        );
    }

    /**
     * Authenticated admin action to trigger a force-update policy (global, plant, or node).
     */
    public function forceUpdate(Request $request)
    {
        $validated = $request->validate([
            'scope' => 'required|in:global,plant,node',
            'plant' => 'nullable|string|max:50|required_if:scope,plant,node',
            'line' => 'nullable|string|max:50|required_if:scope,node',
            'side' => 'nullable|string|max:20|required_if:scope,node',
        ]);

        $policy = $this->updateService->triggerForceUpdate(
            $validated['scope'],
            $validated['plant'] ?? null,
            $validated['line'] ?? null,
            $validated['side'] ?? null,
            $request->user()?->name ?? 'admin'
        );

        $scopeLabel = match ($policy->scope) {
            'global' => 'All Plants (Global Fleet)',
            'plant' => "Plant {$policy->plant}",
            'node' => "Plant {$policy->plant} | Line {$policy->line} | Side {$policy->side}",
        };

        $message = "Force update triggered for {$scopeLabel} (Target v{$policy->target_version}, Nonce: {$policy->force_nonce}).";

        if ($request->wantsJson()) {
            return response()->json(['message' => $message, 'policy' => $policy], 200);
        }

        return back()->with('success', $message);
    }

    /**
     * Authenticated admin action to cancel an active force-update policy.
     */
    public function cancelForceUpdate(Request $request)
    {
        $validated = $request->validate([
            'scope' => 'required|in:global,plant,node',
            'plant' => 'nullable|string|max:50|required_if:scope,plant,node',
            'line' => 'nullable|string|max:50|required_if:scope,node',
            'side' => 'nullable|string|max:20|required_if:scope,node',
        ]);

        $this->updateService->cancelForceUpdate(
            $validated['scope'],
            $validated['plant'] ?? null,
            $validated['line'] ?? null,
            $validated['side'] ?? null
        );

        $message = "Force update policy cancelled for scope '{$validated['scope']}'.";

        if ($request->wantsJson()) {
            return response()->json(['message' => $message], 200);
        }

        return back()->with('success', $message);
    }

    /**
     * Authenticated admin action to update the legacy Auto-Update-Runner rollout signal (agent-rollout.json).
     */
    public function updateRollout(Request $request)
    {
        $validated = $request->validate([
            'enabled' => 'nullable|boolean',
            'mode' => 'required|in:allowlist,all',
            'plants' => 'nullable|string|max:500',
            'lines' => 'nullable|string|max:1000',
            'nodes' => 'nullable|string|max:1000',
            'ips' => 'nullable|string|max:2000',
        ]);

        $splitList = static fn (?string $raw): array => $raw
            ? preg_split('/[\s,;]+/', trim($raw), -1, PREG_SPLIT_NO_EMPTY) ?: []
            : [];

        $enabled = $request->boolean('enabled');
        $config = $this->updateService->saveRolloutConfig(
            $enabled,
            $validated['mode'],
            $splitList($validated['plants'] ?? null),
            $splitList($validated['lines'] ?? null),
            $splitList($validated['nodes'] ?? null),
            $splitList($validated['ips'] ?? null),
            $request->user()?->name ?? 'admin'
        );

        $stateLabel = $config['enabled']
            ? ($config['mode'] === 'all' ? 'ENABLED (All Lines)' : 'ENABLED (Allowlist)')
            : 'PAUSED (Disabled)';

        $message = "Legacy line rollout signal updated: {$stateLabel}.";

        if ($request->wantsJson()) {
            return response()->json(['message' => $message, 'rollout' => $config], 200);
        }

        return back()->with('success', $message);
    }
}
