# Collider Generation

Adds colliders to imported models, chosen on the Colliders tab of a model's import settings:

- **Primitives:** a few boxes, spheres, capsules and cylinders around each mesh.
- **Convex Hulls:** convex mesh colliders that follow uneven shapes more closely. Needs watertight meshes.
- **Mesh:** the exact triangles, for things that don't move.

The convex hulls are found with a port of [CoACD](https://github.com/SarahWeiii/CoACD), under the license in `LICENSE.CoACD`.

`Prowl.Runtime` bundles it.
