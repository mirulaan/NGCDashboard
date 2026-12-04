<?php

namespace App\Services;

use App\Models\AgentUpdatePolicy;
use Illuminate\Support\Str;

class AgentUpdateService
{
    public const MANIFEST_RELATIVE_PATH = 'scripts/update/agent-manifest.json';
    public const ROLLOUT_RELATIVE_PATH = 'scripts/agent-rollout.json';
    public const DOWNLOAD_URL = '/scripts/update/NGCTelemetryAgent.exe';

    /**
     * Read the latest agent build manifest from public/scripts/update/agent-manifest.json.
     * Falls back to config('app.version') and public/scripts/NGCTelemetryAgent.exe if absent.
     *
     * @return array<string, mixed>
     */
    public function getManifest(): array
    {
        $manifestPath = public_path(self::MANIFEST_RELATIVE_PATH);

        if (is_file($manifestPath)) {
            $raw = @file_get_contents($manifestPath);
            $decoded = $raw ? json_decode($raw, true) : null;
            if (is_array($decoded) && !empty($decoded['version'])) {
                return [
                    'version' => (string) $decoded['version'],
                    'sha256' => $decoded['sha256'] ?? null,
                    'size_bytes' => isset($decoded['size_bytes']) ? (int) $decoded['size_bytes'] : null,
                    'built_at' => $decoded['built_at'] ?? null,
                    'download_url' => $decoded['download_url'] ?? self::DOWNLOAD_URL,
                ];
            }
        }

        // Fallback if manifest hasn't been generated yet
        $updateExe = public_path('scripts/update/NGCTelemetryAgent.exe');
        $fallbackExe = is_file($updateExe) ? $updateExe : public_path('scripts/NGCTelemetryAgent.exe');
        $sha256 = is_file($fallbackExe) ? @hash_file('sha256', $fallbackExe) : null;
        $size = is_file($fallbackExe) ? @filesize($fallbackExe) : null;

        return [
            'version' => (string) config('app.version', '1.0.2'),
            'sha256' => $sha256 ?: null,
            'size_bytes' => $size !== false ? (int) $size : null,
            'built_at' => null,
            'download_url' => is_file($updateExe) ? self::DOWNLOAD_URL : '/scripts/NGCTelemetryAgent.exe',
        ];
    }

    /**
     * Resolve effective update policy using precedence: node > plant > global.
     */
    public function resolveEffectivePolicy(?string $plant = null, ?string $line = null, ?string $side = null): ?AgentUpdatePolicy
    {
        if ($plant !== null && $plant !== '' && $line !== null && $line !== '' && $side !== null && $side !== '') {
            $nodePolicy = AgentUpdatePolicy::where('scope', 'node')
                ->where('plant', $plant)
                ->where('line', $line)
                ->where('side', strtoupper($side))
                ->first();
            if ($nodePolicy && $nodePolicy->force_update) {
                return $nodePolicy;
            }
        }

        if ($plant !== null && $plant !== '') {
            $plantPolicy = AgentUpdatePolicy::where('scope', 'plant')
                ->where('plant', $plant)
                ->whereNull('line')
                ->whereNull('side')
                ->first();
            if ($plantPolicy && $plantPolicy->force_update) {
                return $plantPolicy;
            }
        }

        $globalPolicy = AgentUpdatePolicy::where('scope', 'global')
            ->whereNull('plant')
            ->whereNull('line')
            ->whereNull('side')
            ->first();

        if ($globalPolicy && $globalPolicy->force_update) {
            return $globalPolicy;
        }

        return null;
    }

    /**
     * Build the compact `update` block returned inside POST /api/system-status and GET /api/agent/version.
     *
     * @return array<string, mixed>
     */
    public function resolveUpdatePayload(?string $plant = null, ?string $line = null, ?string $side = null, ?string $currentVersion = null): array
    {
        $manifest = $this->getManifest();
        $policy = $this->resolveEffectivePolicy($plant, $line, $side);
        $latestVersion = $manifest['version'];

        $updateAvailable = false;
        if (!empty($currentVersion) && !empty($latestVersion)) {
            $updateAvailable = version_compare(ltrim($latestVersion, 'vV'), ltrim($currentVersion, 'vV'), '>');
        }

        return [
            'latest_version' => $latestVersion,
            'current_version' => $currentVersion,
            'update_available' => $updateAvailable,
            'force_update' => $policy ? (bool) $policy->force_update : false,
            'force_nonce' => $policy?->force_nonce,
            'policy_scope' => $policy?->scope ?? 'none',
            'download_url' => $manifest['download_url'],
            'sha256' => $manifest['sha256'],
            'size_bytes' => $manifest['size_bytes'],
            'built_at' => $manifest['built_at'],
        ];
    }

    /**
     * Trigger a force-update policy at global, plant, or node scope with a fresh nonce.
     */
    public function triggerForceUpdate(
        string $scope,
        ?string $plant = null,
        ?string $line = null,
        ?string $side = null,
        ?string $triggeredBy = null
    ): AgentUpdatePolicy {
        $manifest = $this->getManifest();
        $normalizedSide = $side !== null && $side !== '' ? strtoupper($side) : null;

        $attributes = match ($scope) {
            'global' => ['scope' => 'global', 'plant' => null, 'line' => null, 'side' => null],
            'plant' => ['scope' => 'plant', 'plant' => $plant, 'line' => null, 'side' => null],
            'node' => ['scope' => 'node', 'plant' => $plant, 'line' => $line, 'side' => $normalizedSide],
            default => throw new \InvalidArgumentException("Invalid policy scope: {$scope}"),
        };

        return AgentUpdatePolicy::updateOrCreate($attributes, [
            'target_version' => $manifest['version'],
            'force_update' => true,
            'force_nonce' => Str::lower(Str::random(16)),
            'triggered_by' => $triggeredBy,
            'triggered_at' => now(),
        ]);
    }

    /**
     * Cancel an active force-update policy at global, plant, or node scope.
     */
    public function cancelForceUpdate(string $scope, ?string $plant = null, ?string $line = null, ?string $side = null): void
    {
        $query = AgentUpdatePolicy::where('scope', $scope);

        if ($scope === 'global') {
            $query->whereNull('plant')->whereNull('line')->whereNull('side');
        } elseif ($scope === 'plant') {
            $query->where('plant', $plant)->whereNull('line')->whereNull('side');
        } elseif ($scope === 'node') {
            $query->where('plant', $plant)->where('line', $line)->where('side', strtoupper((string) $side));
        }

        $query->update([
            'force_update' => false,
        ]);
    }

    /**
     * Read the legacy Auto-Update-Runner rollout gate from public/scripts/agent-rollout.json.
     *
     * @return array<string, mixed>
     */
    public function getRolloutConfig(): array
    {
        $path = public_path(self::ROLLOUT_RELATIVE_PATH);
        $defaults = [
            'enabled' => false,
            'mode' => 'allowlist',
            'plants' => [],
            'lines' => [],
            'nodes' => [],
            'ips' => [],
            'updated_by' => null,
            'updated_at' => null,
        ];

        if (!is_file($path)) {
            return $defaults;
        }

        $raw = @file_get_contents($path);
        $decoded = $raw ? json_decode($raw, true) : null;
        if (!is_array($decoded)) {
            return $defaults;
        }

        return [
            'enabled' => (bool) ($decoded['enabled'] ?? false),
            'mode' => in_array(($decoded['mode'] ?? ''), ['allowlist', 'all'], true) ? $decoded['mode'] : 'allowlist',
            'plants' => array_values(array_map('strval', (array) ($decoded['plants'] ?? []))),
            'lines' => array_values(array_map('strval', (array) ($decoded['lines'] ?? []))),
            'nodes' => array_values(array_map('strval', (array) ($decoded['nodes'] ?? []))),
            'ips' => array_values(array_map('strval', (array) ($decoded['ips'] ?? []))),
            'updated_by' => $decoded['updated_by'] ?? null,
            'updated_at' => $decoded['updated_at'] ?? null,
        ];
    }

    /**
     * Save the legacy Auto-Update-Runner rollout gate to public/scripts/agent-rollout.json.
     *
     * @param  array<int, string>  $plants
     * @param  array<int, string>  $lines
     * @param  array<int, string>  $nodes
     * @param  array<int, string>  $ips
     * @return array<string, mixed>
     */
    public function saveRolloutConfig(
        bool $enabled,
        string $mode,
        array $plants,
        array $lines,
        array $nodes,
        array $ips,
        ?string $updatedBy = null
    ): array {
        $payload = [
            'enabled' => $enabled,
            'mode' => $mode === 'all' ? 'all' : 'allowlist',
            'plants' => array_values(array_unique(array_filter(array_map('trim', $plants), fn ($v) => $v !== ''))),
            'lines' => array_values(array_unique(array_filter(array_map('trim', $lines), fn ($v) => $v !== ''))),
            'nodes' => array_values(array_unique(array_filter(array_map('trim', $nodes), fn ($v) => $v !== ''))),
            'ips' => array_values(array_unique(array_filter(array_map('trim', $ips), fn ($v) => $v !== ''))),
            'updated_by' => $updatedBy,
            'updated_at' => now()->toIso8601String(),
        ];

        $path = public_path(self::ROLLOUT_RELATIVE_PATH);
        $dir = dirname($path);
        if (!is_dir($dir)) {
            @mkdir($dir, 0755, true);
        }
        file_put_contents($path, json_encode($payload, JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES) . PHP_EOL);

        return $payload;
    }
}
