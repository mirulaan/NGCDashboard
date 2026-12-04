<?php

use App\Models\AgentUpdatePolicy;
use App\Models\User;
use Illuminate\Foundation\Testing\RefreshDatabase;

uses(RefreshDatabase::class);

test('version endpoint returns manifest info and respects node > plant > global precedence', function () {
    AgentUpdatePolicy::create([
        'scope' => 'global',
        'target_version' => '1.1.0',
        'force_update' => true,
        'force_nonce' => 'global-nonce',
        'triggered_at' => now(),
    ]);

    AgentUpdatePolicy::create([
        'scope' => 'plant',
        'plant' => '9',
        'target_version' => '1.1.0',
        'force_update' => true,
        'force_nonce' => 'plant-9-nonce',
        'triggered_at' => now(),
    ]);

    AgentUpdatePolicy::create([
        'scope' => 'node',
        'plant' => '9',
        'line' => '93',
        'side' => 'L',
        'target_version' => '1.1.0',
        'force_update' => true,
        'force_nonce' => 'node-9-93-l-nonce',
        'triggered_at' => now(),
    ]);

    // Node policy wins
    $this->getJson('/api/agent/version?plant=9&line=93&side=L&current_version=1.0.2')
        ->assertStatus(200)
        ->assertJsonPath('force_update', true)
        ->assertJsonPath('force_nonce', 'node-9-93-l-nonce')
        ->assertJsonPath('policy_scope', 'node');

    // Plant policy wins over global for another line in Plant 9
    $this->getJson('/api/agent/version?plant=9&line=94&side=R&current_version=1.0.2')
        ->assertStatus(200)
        ->assertJsonPath('force_update', true)
        ->assertJsonPath('force_nonce', 'plant-9-nonce')
        ->assertJsonPath('policy_scope', 'plant');

    // Global policy applies to other plants
    $this->getJson('/api/agent/version?plant=8&line=10&side=L&current_version=1.0.2')
        ->assertStatus(200)
        ->assertJsonPath('force_update', true)
        ->assertJsonPath('force_nonce', 'global-nonce')
        ->assertJsonPath('policy_scope', 'global');
});

test('system-status store response includes update block', function () {
    AgentUpdatePolicy::create([
        'scope' => 'plant',
        'plant' => '9',
        'target_version' => '1.1.0',
        'force_update' => true,
        'force_nonce' => 'telemetry-nonce',
        'triggered_at' => now(),
    ]);

    $response = $this->postJson('/api/system-status', [
        'Plant' => '9',
        'Line' => '93',
        'Tier 1' => 'L',
        'Agent' => ['Version' => '1.0.2'],
    ]);

    $response->assertStatus(200)
        ->assertJsonPath('update.force_update', true)
        ->assertJsonPath('update.force_nonce', 'telemetry-nonce')
        ->assertJsonPath('update.policy_scope', 'plant');
});

test('authenticated admin can trigger and cancel force update', function () {
    $user = User::factory()->create();

    // Unauthenticated should redirect
    $this->post('/agent/force-update', ['scope' => 'global'])
        ->assertRedirect('/login');

    // Trigger plant force update
    $this->actingAs($user)
        ->postJson('/agent/force-update', [
            'scope' => 'plant',
            'plant' => '9',
        ])
        ->assertStatus(200)
        ->assertJsonPath('policy.scope', 'plant')
        ->assertJsonPath('policy.force_update', true);

    expect(AgentUpdatePolicy::where('scope', 'plant')->where('plant', '9')->first()->force_update)->toBeTrue();

    // Cancel plant force update
    $this->actingAs($user)
        ->postJson('/agent/cancel-force-update', [
            'scope' => 'plant',
            'plant' => '9',
        ])
        ->assertStatus(200);

    expect(AgentUpdatePolicy::where('scope', 'plant')->where('plant', '9')->first()->force_update)->toBeFalse();
});

test('authenticated admin can view settings and update legacy rollout signal', function () {
    $user = User::factory()->create();
    $rolloutPath = public_path('scripts/agent-rollout.json');
    $backup = is_file($rolloutPath) ? file_get_contents($rolloutPath) : null;

    try {
        $this->post('/agent/rollout', ['mode' => 'all'])
            ->assertRedirect('/login');

        $this->actingAs($user)
            ->get('/settings')
            ->assertStatus(200)
            ->assertSee('Legacy Line Migration');

        $this->actingAs($user)
            ->postJson('/agent/rollout', [
                'enabled' => '1',
                'mode' => 'allowlist',
                'plants' => '9',
                'lines' => '93, 94',
                'nodes' => '9-93-L',
                'ips' => '172.16.199.8',
            ])
            ->assertStatus(200)
            ->assertJsonPath('rollout.enabled', true)
            ->assertJsonPath('rollout.mode', 'allowlist')
            ->assertJsonPath('rollout.plants', ['9'])
            ->assertJsonPath('rollout.lines', ['93', '94'])
            ->assertJsonPath('rollout.nodes', ['9-93-L'])
            ->assertJsonPath('rollout.ips', ['172.16.199.8']);
    } finally {
        if ($backup !== null) {
            file_put_contents($rolloutPath, $backup);
        } else {
            @unlink($rolloutPath);
        }
    }
});
