<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::create('agent_update_policies', function (Blueprint $table) {
            $table->id();
            $table->string('scope', 20)->index(); // global, plant, node
            $table->string('plant', 50)->nullable()->index();
            $table->string('line', 50)->nullable();
            $table->string('side', 20)->nullable();
            $table->string('target_version', 50)->nullable();
            $table->boolean('force_update')->default(false);
            $table->string('force_nonce', 64)->nullable();
            $table->string('triggered_by', 100)->nullable();
            $table->timestamp('triggered_at')->nullable();
            $table->timestamps();

            $table->index(['scope', 'plant', 'line', 'side'], 'agent_update_policies_lookup_idx');
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('agent_update_policies');
    }
};
